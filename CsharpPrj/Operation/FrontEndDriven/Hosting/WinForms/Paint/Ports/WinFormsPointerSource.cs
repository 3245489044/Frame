#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Interaction;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using FrameworkAbstractions.Input;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Ports;

/// <summary>
/// WinForms 指针来源（<see cref="ISurfacePointerSource"/> 的唯一实现）：事件驱动，无定时轮询。
/// <para>坐标归一化到窗口客户区 DIP（96 基准）；窗口外/未挂载 ⇒ 显式不可用。</para>
/// <para>输入源：应用消息过滤器（<see cref="IMessageFilter"/>）而非 <c>Form.MouseMove</c>——
/// WinForms 鼠标消息不冒泡，窗体级事件在子控件/分栏面板上收不到；过滤器能覆盖同一 UI 线程上的所有子 HWND。</para>
/// <para>按键分支（2026-11-10）：放行 <c>WM_LBUTTONDOWN</c>/<c>WM_LBUTTONUP</c>/<c>WM_CAPTURECHANGED</c>，
/// 驱动 <see cref="CardDragSession"/>；按下 SetCapture、抬起/取消 ReleaseCapture。</para>
/// <para>测试注入（2026-11-10）：<see cref="ISurfacePointerInjector.TryMoveTo"/> 复用同一
/// <see cref="ApplyPointer"/> 后续路径（Sample → 按键分支 → NotifyChanged），不另开渲染/发布分支。</para>
/// </summary>
public sealed class WinFormsPointerSource : ISurfacePointerSource, ISurfacePointerInjector, IMessageFilter
{
    private const int WmMouseMove = 0x0200;
    private const int WmMouseLeave = 0x02A3;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmCaptureChanged = 0x0215;

    /// <summary>进程内单例（无状态注册，状态按窗口更新）。</summary>
    public static readonly WinFormsPointerSource Instance = new();

    [ThreadStatic]
    private static bool _filterInstalledOnThread;

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    /// <summary>
    /// 「本指针源当前附着在哪个窗口」的**唯一账本**（单写者：<see cref="Attach"/>/<see cref="Detach"/>）。
    /// <para>修前这里是双账：一张 <c>ConditionalWeakTable</c> 记「挂过哪些窗体」+ 本字段记「当前窗体」，
    /// 两本账在 Detach 时不同步（`_form` 不清空，存活窗体摘除后仍被判为已挂载）。订阅是否已建立改由
    /// 「命名处理器 + <c>-=</c> 前置」保证幂等，不再需要第二本账。</para>
    /// </summary>
    private WeakReference<Form>? _form;

    /// <summary>
    /// 每窗独立输入状态。消息过滤器是进程级的，但坐标、按下态和捕获不能被最后 Attach 的窗口覆盖。
    /// Form 作为条件弱表 key，不延长窗口寿命；UI 线程写，Compose 线程通过样本读取器读不可变快照。
    /// </summary>
    private readonly ConditionalWeakTable<Form, WindowPointerState> _windowStates = new();

    private WindowPointerState? _activeState;
    private volatile bool _syntheticInput;
    private long _notifyCount;

    private sealed class WindowPointerState
    {
        public float X;
        public float Y;
        public long Stamp;
        public volatile bool Inside;
        public bool ButtonDown;
        public Control? CaptureTarget;
    }

    private WinFormsPointerSource()
    {
    }

    /// <summary>指针状态变化（UI 线程；订阅方自行做节拍合并）。兼容旧订阅者，不携带窗口身份。</summary>
    public event Action? Changed;

    /// <summary>携带窗口身份的内部通知；每个窗口 host 只处理自己的事件，避免多窗互相发布。</summary>
    internal event Action<Form>? WindowChanged;

    /// <summary>通知真正发出的累计次数（活动期闸门抑制时不增加；诊断/用例判「注入是否走到发布」）。</summary>
    public long NotifyCount => Interlocked.Read(ref _notifyCount);

    /// <summary>当前是否处于合成输入窗口期（仅注入调用栈内为 true）。</summary>
    public bool IsSyntheticInput => _syntheticInput;

    /// <summary>注入面就绪态（已挂窗口 ⇒ true；未挂载 ⇒ 命令必须判红，不允许静默跳过）。</summary>
    public bool IsAvailable => Current() is not null;

    /// <summary>端口就绪态（已挂窗口 ⇒ Ready）。</summary>
    public PortStatus Status
        => Current() is null
            ? PortStatus.Missing(PortKind.Pointer, "pointer-source-missing")
            : PortStatus.Ready(PortKind.Pointer);

    /// <summary>读取最近一次采样（窗口外 ⇒ <see cref="SurfacePointerState.Unavailable"/> 语义的坐标 + Inside=false）。</summary>
    public SurfacePointerState Read()
    {
        var form = Current();
        if (form is null) return SurfacePointerState.Unavailable;
        return ReadState(StateOf(form));
    }

    /// <summary>读取指定窗口的指针状态；供该窗口 host 发布，避免被其它窗口的当前值覆盖。</summary>
    internal SurfacePointerState Read(Form form)
        => form.IsDisposed ? SurfacePointerState.Unavailable : ReadState(StateOf(form));

    private static SurfacePointerState ReadState(WindowPointerState state)
        => new(state.X, state.Y, state.Inside, state.Stamp) { Down = state.ButtonDown };

    /// <summary>
    /// 合成线程用的**无 Control** 读取器（纯字段读）：不判窗体就绪、不触碰 Form。
    /// <para>全局合成 sample 仍是单值，只绑定当前活动窗；各窗 host 的事件发布使用 <see cref="Read(Form)"/>。</para>
    /// </summary>
    private SurfacePointerState ReadForCompose()
    {
        var state = _activeState;
        return state is null ? SurfacePointerState.Unavailable : ReadState(state);
    }

    /// <summary>左键是否处于按下状态（当前活动窗的原始状态；只读诊断）。</summary>
    internal bool ButtonDown => _activeState?.ButtonDown ?? false;

    /// <summary>当前捕获控件（null = 未捕获；只读诊断）。</summary>
    internal Control? CaptureTarget => _activeState?.CaptureTarget;

    /// <summary>挂载窗口输入源（幂等；UI 线程调用）。</summary>
    /// <param name="form">目标窗口。</param>
    public static void Ensure(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        Instance.Attach(form);
    }

    private void Attach(Form form)
    {
        _form = new WeakReference<Form>(form);
        _activeState = StateOf(form);
        // 合成期指针采样（对齐到合成入口）只认这一个源：挂载即推入，卸载即摘除。
        // 推入的是「无 Control 读取器」而不是 Read()：Compose 在后台线程，契约禁止触碰 Control。
        // 注意：这是进程级单值，只能指向当前活动窗；每窗 host 的发布不经过它。
        SurfacePointerComposeSample.Bind(ReadForCompose);
        // 先摘再挂：同一窗体重复 Ensure 只保留一次订阅（匿名 lambda 无法摘除是 V-05 的成因）。
        form.Disposed -= OnFormDisposed;
        form.Disposed += OnFormDisposed;
        // 窗口失焦 = 拖拽必须确定性结束（不能留下卡住的会话）。
        form.Deactivate -= OnFormDeactivate;
        form.Deactivate += OnFormDeactivate;

        if (_filterInstalledOnThread) return;
        _filterInstalledOnThread = true;
        // 过滤器挂在当前 UI 线程的消息循环上：子控件（含 SplitterPanel）的 WM_MOUSEMOVE 也会经过这里。
        Application.AddMessageFilter(this);
    }

    private void OnFormDisposed(object? sender, EventArgs e)
    {
        if (sender is Form form) Detach(form);
    }

    private void OnFormDeactivate(object? sender, EventArgs e)
    {
        if (sender is Form form) ForceEndDrag(form, "window-deactivate");
    }

    private void Detach(Form form)
    {
        // 订阅随账本一起摘除：窗体销毁后不得再回灌本源（也无法再回灌）。
        form.Deactivate -= OnFormDeactivate;
        form.Disposed -= OnFormDisposed;

        var state = StateOf(form);
        EndWindowDrag(form, state, "window-detached", notify: false);
        state.Inside = false;
        state.Stamp = Environment.TickCount64;

        // 只有当前活动窗的 Detach 才能清 _form / 全局 sample；其它窗的拆卸不得使活动窗失联。
        if (_form is null || !_form.TryGetTarget(out var tracked) || !ReferenceEquals(tracked, form)) return;
        _form = null;
        _activeState = null;
        SurfacePointerComposeSample.Bind(null);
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

        // 消息可能来自任一已附着的 Form/HWND，不能使用「最后 Attach 的窗口」去解释客户坐标。
        // 且消息 HWND 多半是**子控件**（Panel/SplitterPanel 等不会把 MouseMove 冒泡给窗体），
        // 因此必须由命中控件反查其宿主 Form：Form.FromHandle 只认「句柄本身就是窗体」，
        // 对子控件句柄返回 null，会让子控件上的指针消息被整体丢弃（过滤器形同只在窗体空白处生效）。
        var form = ResolveHostForm(m.HWnd);
        if (form is null || form.IsDisposed || !_windowStates.TryGetValue(form, out _)) return false;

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
            if (!inside) ClearInside(form);
            return false;
        }

        ApplyPointer(form, client, inside, m.Msg);
        return false;
    }

    /// <summary>
    /// 由消息 HWND 反查宿主窗体：句柄本身是窗体 → 直接返回；句柄是子控件 → 沿 Control 链找其 Form。
    /// 非本进程/WinForms 的句柄返回 null（不猜测）。
    /// </summary>
    private static Form? ResolveHostForm(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var control = Control.FromHandle(hwnd);
        if (control is null) return null;
        return control as Form ?? control.FindForm();
    }

    /// <summary>
    /// 指针消息的**唯一后续路径**：采样 → 按键/拖拽分支 → 通知闸。
    /// <para>真实鼠标（<see cref="IMessageFilter.PreFilterMessage"/>）与测试注入（<see cref="TryMoveTo"/>）都只走这里，
    /// 不存在「注入后另走一条渲染/发布分支」的情况。</para>
    /// </summary>
    private void ApplyPointer(Form form, System.Drawing.Point client, bool inside, int message)
    {
        var windowState = StateOf(form);
        var wasInside = windowState.Inside;
        // 按下/抬起必须先于采样：否则本拍交付的相位仍是上一拍（Down 事件带 Down=false）。
        if (message == WmLeftButtonDown) windowState.ButtonDown = true;
        else if (message == WmLeftButtonUp) windowState.ButtonDown = false;
        var state = Sample(form, client, inside);

        switch (message)
        {
            case WmLeftButtonDown:
                var capture = CardDragSession.Instance.PointerPressed(form, state, client);
                if (capture is not null) SetCapture(form, windowState, capture);
                break;

            case WmLeftButtonUp:
                CardDragSession.Instance.PointerReleased(state);
                ReleaseCapture(windowState);
                break;

            default:
                if (windowState.ButtonDown) CardDragSession.Instance.PointerMoved(state);
                break;
        }

        // 只有收到输入的窗口发布变化；其它窗口的 pending 不被唤醒或清空。
        NotifyChanged(form, windowState, wasInside, force: message is WmLeftButtonDown or WmLeftButtonUp);
    }

    /// <inheritdoc />
    public bool TryMoveTo(int clientX, int clientY, int settleMs, out string evidence)
    {
        var form = Current();
        if (form is null)
        {
            evidence = "pointer-source-not-attached";
            return false;
        }

        var revisionBefore = SurfaceLightRegistry.PointerRevision;
        var snapshotBefore = SurfaceRefreshHost.LookupSnapshot(form);

        void Apply() => InjectSyntheticMove(form, new System.Drawing.Point(clientX, clientY));

        try
        {
            if (form.InvokeRequired) form.Invoke((Action)Apply);
            else Apply();
        }
        catch (Exception ex)
        {
            evidence = "inject-failed:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }

        var watch = Stopwatch.StartNew();
        var budget = Math.Clamp(settleMs, 50, 5000);

        // 等发布：指针发射体是否真的进了 registry（<0.5DIP 去重 / 命中卡为 0 时都会提前返回）。
        while (SurfaceLightRegistry.PointerRevision == revisionBefore && watch.ElapsedMilliseconds < budget)
            Thread.Sleep(5);

        var published = SurfaceLightRegistry.PointerRevision != revisionBefore;

        // 等合帧：命中卡为 0 时 host 不 Kick（产不出新帧），这不属于注入失败，只记录代次。
        // 判据含 Kind：NoHost→Available 也是「产出了新帧」，不得因两边代次都取不到而误判为没变。
        var composeBudget = Math.Min(budget, 400);
        while (published && watch.ElapsedMilliseconds < composeBudget)
        {
            if (!SameSnapshot(snapshotBefore, SurfaceRefreshHost.LookupSnapshot(form))) break;
            Thread.Sleep(5);
        }

        evidence = $"client={clientX},{clientY} inside={form.ClientRectangle.Contains(new System.Drawing.Point(clientX, clientY))} " +
                   $"published={published} gen={DescribeSnapshot(snapshotBefore)}->{DescribeSnapshot(SurfaceRefreshHost.LookupSnapshot(form))} " +
                   $"notify={NotifyCount} ms={watch.ElapsedMilliseconds}";
        return true;
    }

    /// <summary>两次查找是否指向同一帧（Kind 相同且代次相同；未知态之间不互相当作新帧）。</summary>
    private static bool SameSnapshot(in SurfaceRefreshHost.SurfaceSnapshotLookup before, in SurfaceRefreshHost.SurfaceSnapshotLookup after)
        => before.Kind == after.Kind && Equals(before.Snapshot?.Generation, after.Snapshot?.Generation);

    /// <summary>取证字段（未知态写 Kind 名，不写 0——0 是合法首帧代次，会与「无快照」混淆）。</summary>
    private static string DescribeSnapshot(in SurfaceRefreshHost.SurfaceSnapshotLookup lookup)
        => lookup.Snapshot is { } snapshot ? snapshot.Generation.ToString() : lookup.Kind.ToString();

    private void InjectSyntheticMove(Form form, System.Drawing.Point client)
    {
        var inside = form.ClientRectangle.Contains(client);
        _syntheticInput = true;
        try
        {
            ApplyPointer(form, client, inside, WmMouseMove);
        }
        finally
        {
            _syntheticInput = false;
        }
    }

    /// <summary>
    /// 采样当前指针（只更新状态，不发通知）。
    /// <para>按键拖拽需要窗口外的位移，因此 <paramref name="inside"/> 为 false 时仍更新坐标（与旧「离开即冻结」不同）。</para>
    /// </summary>
    private SurfacePointerState Sample(Form form, System.Drawing.Point client, bool inside)
    {
        var state = StateOf(form);
        state.X = SurfaceLocMath.DipsOf(client.X, form.DeviceDpi);
        state.Y = SurfaceLocMath.DipsOf(client.Y, form.DeviceDpi);
        state.Inside = inside;
        state.Stamp = Environment.TickCount64;
        // 不在这里回写 _form：采样只产指针状态，附着关系由 Attach/Detach 单一写者维护。
        return ReadState(state);
    }

    private WindowPointerState StateOf(Form form) => _windowStates.GetOrCreateValue(form);

    /// <summary>
    /// 指针光通知（保留既有语义：仅在进入客户区或自内向外离开时触发）。
    /// <para><b>活动期按节拍发，不是不发</b>：拖拽/飞行时 <see cref="CarrierActivityClock"/> 在跑，
    /// 旧口径直接 return ⇒ 指针光斑冻住；现在由 <see cref="SurfacePointerEmissionPolicy"/> 按固定节拍放行
    ///（20Hz），结构性事件（按下/抬起/离开）用 <paramref name="force"/> 立即放行。</para>
    /// </summary>
    /// <param name="wasInside">进入本消息前是否在客户区内。</param>
    /// <param name="force">true = 结构性事件，跳过活动期节拍限制。</param>
    private void NotifyChanged(
        Form form, WindowPointerState state, bool wasInside, bool force = false)
    {
        if (!state.Inside && !wasInside) return;
        if (!SurfacePointerEmissionPolicy.Allows(Environment.TickCount64, CarrierActivityClock.IsActive, force))
            return;
        Interlocked.Increment(ref _notifyCount);
        WindowChanged?.Invoke(form);
        Changed?.Invoke();
    }

    private void SetCapture(Form form, WindowPointerState state, Control target)
    {
        if (target.IsDisposed || !target.IsHandleCreated) return;
        state.CaptureTarget = target;
        try
        {
            target.Capture = true;
        }
        catch (Exception)
        {
            state.CaptureTarget = null;
        }
    }

    /// <summary>释放本窗捕获（先清引用，避免自己释放触发的 WM_CAPTURECHANGED 被误判为「被夺走」）。</summary>
    private void ReleaseCapture(WindowPointerState state)
    {
        var target = state.CaptureTarget;
        state.CaptureTarget = null;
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
        // 捕获通知可能属于任一窗口；逐窗核对，只有确实失去捕获的窗口才结束自己的拖拽。
        foreach (var form in AttachedFormsSnapshot())
        {
            if (!_windowStates.TryGetValue(form, out var state)) continue;
            var target = state.CaptureTarget;
            if (target is null) continue;
            if (!target.IsDisposed && target.IsHandleCreated && GetCapture() == target.Handle) continue;
            EndWindowDrag(form, state, "capture-changed", notify: true);
        }
    }

    private System.Collections.Generic.IReadOnlyList<Form> AttachedFormsSnapshot()
    {
        var forms = new System.Collections.Generic.List<Form>();
        foreach (var pair in _windowStates)
            if (!pair.Key.IsDisposed) forms.Add(pair.Key);
        return forms;
    }

    /// <summary>兼容入口：结束当前活动窗拖拽；新代码应使用带 Form 的重载。</summary>
    internal void ForceEndDrag(string reason)
    {
        var form = Current();
        if (form is not null) ForceEndDrag(form, reason);
    }

    internal void ForceEndDrag(Form form, string reason)
    {
        if (!_windowStates.TryGetValue(form, out var state)) return;
        EndWindowDrag(form, state, reason, notify: true);
    }

    private void EndWindowDrag(Form form, WindowPointerState state, string reason, bool notify)
    {
        var wasButtonDown = state.ButtonDown;
        state.ButtonDown = false;
        // 拖拽会话当前是进程级单例；仅当结束的是拥有捕获/按下态的窗口时才取消，避免 B 窗失焦杀掉 A 窗会话。
        if (wasButtonDown || ReferenceEquals(_activeState, state)) CardDragSession.Instance.Cancel(reason);
        ReleaseCapture(state);
        // 活动期节拍可能吞掉了最后一条位移：拖拽结束强制发一次（否则光斑停在节流窗口内的旧位置）。
        if (notify && wasButtonDown) NotifyChanged(form, state, state.Inside, force: true);
    }

    private void ClearInside(Form form)
    {
        var state = StateOf(form);
        if (!state.Inside) return;
        state.Inside = false;
        state.Stamp = Environment.TickCount64;
        // 离开客户区是结构性事件（权重 0↔峰值，所有镜面一起变）：必须立即通知，不受活动期节拍限制。
        // 与位移共用同一条发射闸（policy 的唯一调用点 + 同一次计数/通知），不另写一份同义收尾。
        NotifyChanged(form, state, wasInside: true, force: true);
    }

    private Form? Current()
        => _form is not null && _form.TryGetTarget(out var form) && !form.IsDisposed && form.IsHandleCreated
            ? form
            : null;

    /// <summary>
    /// 全局 <c>SurfaceLightRegistry.Pointer</c> 仍是单值时的最小发布所有权校验。
    /// 非活动窗不得覆盖活动窗；只有当前 owner，或已无活动窗时的清空操作可以发布。
    /// </summary>
    internal bool CanPublishGlobal(Form form, bool clearing)
    {
        var current = Current();
        return current is null ? clearing : ReferenceEquals(current, form);
    }
}
