#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SurfacePaint.Contracts;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// WinForms 指针来源（<see cref="ISurfacePointerSource"/> 的唯一实现）：事件驱动，无定时轮询。
/// <para>坐标归一化到窗口客户区 DIP（96 基准）；窗口外/未挂载 ⇒ 显式不可用。</para>
/// <para>输入源：应用消息过滤器（<see cref="IMessageFilter"/>）而非 <c>Form.MouseMove</c>——
/// WinForms 鼠标消息不冒泡，窗体级事件在子控件/分栏面板上收不到；过滤器能覆盖同一 UI 线程上的所有子 HWND。</para>
/// <para>按键分支（2026-11-10）：放行 <c>WM_LBUTTONDOWN</c>/<c>WM_LBUTTONUP</c>/<c>WM_CAPTURECHANGED</c>，
/// 驱动 <see cref="CardDragSession"/>；按下 SetCapture、抬起/取消 ReleaseCapture。</para>
/// </summary>
public sealed class WinFormsPointerSource : ISurfacePointerSource, IMessageFilter
{
    private const int WmMouseMove = 0x0200;
    private const int WmMouseLeave = 0x02A3;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmCaptureChanged = 0x0215;

    /// <summary>进程内单例（无状态注册，状态按窗口更新）。</summary>
    public static readonly WinFormsPointerSource Instance = new();

    private static readonly ConditionalWeakTable<Form, object> Attached = new();
    private static readonly object Marker = new();

    [ThreadStatic]
    private static bool _filterInstalledOnThread;

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    private WeakReference<Form>? _form;
    private float _x;
    private float _y;
    private long _stamp;
    private volatile bool _inside;

    private bool _buttonDown;
    private Control? _captureTarget;

    private WinFormsPointerSource()
    {
    }

    /// <summary>指针状态变化（UI 线程；订阅方自行做节拍合并）。</summary>
    public event Action? Changed;

    /// <summary>端口就绪态（已挂窗口 ⇒ Ready）。</summary>
    public PortStatus Status
        => Current() is null
            ? PortStatus.Missing(PortKind.Pointer, "pointer-source-missing")
            : PortStatus.Ready(PortKind.Pointer);

    /// <summary>读取最近一次采样（窗口外 ⇒ <see cref="SurfacePointerState.Unavailable"/> 语义的坐标 + Inside=false）。</summary>
    public SurfacePointerState Read()
    {
        if (Current() is null) return SurfacePointerState.Unavailable;
        return new SurfacePointerState(_x, _y, _inside, _stamp);
    }

    /// <summary>左键是否处于按下状态（拖拽会话的原始状态；只读诊断）。</summary>
    internal bool ButtonDown => _buttonDown;

    /// <summary>当前捕获控件（null = 未捕获；只读诊断）。</summary>
    internal Control? CaptureTarget => _captureTarget;

    /// <summary>挂载窗口输入源（幂等；UI 线程调用）。</summary>
    /// <param name="form">目标窗口。</param>
    public static void Ensure(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        if (!Attached.TryGetValue(form, out _))
        {
            Attached.Add(form, Marker);
            form.Disposed += (_, _) => Instance.Detach(form);
            // 窗口失焦 = 拖拽必须确定性结束（不能留下卡住的会话）。
            form.Deactivate += (_, _) => Instance.ForceEndDrag("window-deactivate");
        }
        Instance.Attach(form);
    }

    private void Attach(Form form)
    {
        _form = new WeakReference<Form>(form);
        if (_filterInstalledOnThread) return;
        _filterInstalledOnThread = true;
        // 过滤器挂在当前 UI 线程的消息循环上：子控件（含 SplitterPanel）的 WM_MOUSEMOVE 也会经过这里。
        Application.AddMessageFilter(this);
    }

    private void Detach(Form form)
    {
        if (_form is not null && _form.TryGetTarget(out var tracked) && ReferenceEquals(tracked, form))
        {
            ForceEndDrag("window-detached");
            _inside = false;
            _stamp = Environment.TickCount64;
        }
    }

    bool IMessageFilter.PreFilterMessage(ref Message m)
    {
        // 捕获被夺走 / 被系统释放：只有实际捕获已不在我们手里时才结束会话。
        if (m.Msg == WmCaptureChanged)
        {
            OnCaptureChanged();
            return false;
        }

        if (m.Msg != WmMouseMove && m.Msg != WmMouseLeave && m.Msg != WmLeftButtonDown && m.Msg != WmLeftButtonUp)
            return false;

        var form = Current();
        if (form is null) return false;

        // 用系统光标位置而非消息坐标：鼠标消息可能落在不同子 HWND 上（客户坐标口径不一致），
        // 且 SplitterPanel 等容器控件不会把 MouseMove 冒泡给窗体。
        System.Drawing.Point client;
        try
        {
            client = form.PointToClient(Control.MousePosition);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var inside = form.ClientRectangle.Contains(client);

        if (m.Msg == WmMouseLeave)
        {
            // WM_MOUSELEAVE 只在光标确实离开窗口客户区时清空，避免「移入子控件」被误判为离开。
            if (!inside) ClearInside();
            return false;
        }

        var wasInside = _inside;
        var state = Sample(form, client, inside);

        switch (m.Msg)
        {
            case WmLeftButtonDown:
                _buttonDown = true;
                var capture = CardDragSession.Instance.PointerPressed(form, state, client);
                if (capture is not null) SetCapture(capture);
                break;

            case WmLeftButtonUp:
                _buttonDown = false;
                CardDragSession.Instance.PointerReleased(state);
                ReleaseCapture();
                break;

            default:
                if (_buttonDown) CardDragSession.Instance.PointerMoved(state);
                break;
        }

        NotifyChanged(wasInside);
        return false;
    }

    /// <summary>
    /// 采样当前指针（只更新状态，不发通知）。
    /// <para>按键拖拽需要窗口外的位移，因此 <paramref name="inside"/> 为 false 时仍更新坐标（与旧「离开即冻结」不同）。</para>
    /// </summary>
    private SurfacePointerState Sample(Form form, System.Drawing.Point client, bool inside)
    {
        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        _x = client.X * 96f / dpi;
        _y = client.Y * 96f / dpi;
        _inside = inside;
        _stamp = Environment.TickCount64;
        _form = new WeakReference<Form>(form);
        return new SurfacePointerState(_x, _y, _inside, _stamp);
    }

    /// <summary>
    /// 指针光通知（保留既有语义：仅在进入客户区或自内向外离开时触发）。
    /// <para><b>绕过整帧 Compose</b>：活动期（拖拽/飞行）时钟在跑时**不发** <see cref="Changed"/>，
    /// 因为订阅链 <c>SurfaceRefreshHost.OnPointerChanged</c> → <c>PublishPointer</c> → <c>MarkDirty("pointer")</c> → <c>Kick</c>
    /// 会触发整窗 Compose（实测上界 51–66ms），动画期不能走这条路。</para>
    /// </summary>
    private void NotifyChanged(bool wasInside)
    {
        if (CarrierActivityClock.IsActive) return;
        if (_inside || wasInside) Changed?.Invoke();
    }

    private void SetCapture(Control target)
    {
        if (target.IsDisposed || !target.IsHandleCreated) return;
        _captureTarget = target;
        try
        {
            target.Capture = true;
        }
        catch (Exception)
        {
            _captureTarget = null;
        }
    }

    /// <summary>释放捕获（先清引用，避免自己释放触发的 WM_CAPTURECHANGED 被误判为「被夺走」）。</summary>
    private void ReleaseCapture()
    {
        var target = _captureTarget;
        _captureTarget = null;
        if (target is null) return;
        try
        {
            if (!target.IsDisposed && target.IsHandleCreated) target.Capture = false;
        }
        catch (Exception)
        {
            // 控件销毁竞态：捕获已随 HWND 消失，无需补救。
        }
    }

    /// <summary>
    /// WM_CAPTURECHANGED 兜底：用 <see cref="GetCapture"/> 复核，只有捕获确实不在本会话控件上才结束。
    /// <para>必须复核：我们 SetCapture 时，旧捕获窗口会收到同一条消息，若只凭消息本身会误杀刚建立的会话。</para>
    /// </summary>
    private void OnCaptureChanged()
    {
        var target = _captureTarget;
        if (target is null) return;
        if (!target.IsDisposed && target.IsHandleCreated && GetCapture() == target.Handle) return;
        ForceEndDrag("capture-changed");
    }

    /// <summary>强制结束拖拽（失焦 / 捕获被夺走 / 窗口销毁）：释放捕获并让会话回 Idle。</summary>
    internal void ForceEndDrag(string reason)
    {
        _buttonDown = false;
        CardDragSession.Instance.Cancel(reason);
        ReleaseCapture();
    }

    private void ClearInside()
    {
        if (!_inside) return;
        _inside = false;
        _stamp = Environment.TickCount64;
        // 离开客户区同样走通知闸：活动期不触发整帧 Compose。
        if (!CarrierActivityClock.IsActive) Changed?.Invoke();
    }

    private Form? Current()
        => _form is not null && _form.TryGetTarget(out var form) && !form.IsDisposed && form.IsHandleCreated
            ? form
            : null;
}
