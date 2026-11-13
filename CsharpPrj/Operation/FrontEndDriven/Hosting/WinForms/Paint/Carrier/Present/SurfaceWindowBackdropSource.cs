#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 窗口级真实背景采集（**唯一 producer**）：每窗口 ≤1 次/2s，`WM_PRINT` 窗体自身，
/// 产出 <see cref="SurfaceTextureFrame"/>（ParentSnapshot）。
/// <para>
/// 两条通道（共用节流间隔与重入闸，各自缓存/版本序列——共用缓存会让"无子控件"读到含子控件的旧帧）：
/// </para>
/// <list type="bullet">
/// <item><see cref="Capture"/>：<c>PRF_CLIENT | PRF_CHILDREN | PRF_ERASEBKGND</c>，含子控件（旧语义，保持兼容）。</item>
/// <item><see cref="CaptureBackground"/>：<c>PRF_CLIENT | PRF_ERASEBKGND</c>，**不含子控件**——分层累加的纯背景基底。</item>
/// </list>
/// <para>失败/节流不得伪造像素：返回 <see cref="SurfaceTextureFrame.Unavailable"/> 并带原因码。</para>
/// <para>
/// <b>生命周期</b>：<see cref="SurfaceTextureFrame.Content"/> 是**源持有的借用位图**（发布后不再写入）。
/// 源替换帧时不立即 Dispose 旧位图，而是把它放进「退休队列」保留
/// <see cref="RetiredRetention"/> 代再释放（2s 节流下 ≥4s 宽限），
/// 避免后台合成线程读到已释放位图（旧实现在替换瞬间释放，与 1Hz 合成存在竞争）。
/// 需要与源缓存解耦的读方改用 <see cref="CaptureBackgroundCopy"/>（按窗口复用一块副本，借用语义）。
/// </para>
/// </summary>
internal static class SurfaceWindowBackdropSource
{
    /// <summary>采集间隔（毫秒；单源 = <see cref="Share.SurfacePaint.Hosting.SurfacePaintSession.BackdropRefreshMs"/>）。</summary>
    internal const int CaptureIntervalMs = Share.SurfacePaint.Hosting.SurfacePaintSession.BackdropRefreshMs;

    /// <summary>退休帧保留代数：当前帧之外再多留 2 代（最坏 3 张整窗位图 ≈ 42 MiB @2560×1440）。</summary>
    private const int RetiredRetention = 2;

    private const int WM_PRINT = 0x0317;
    private const int PRF_CLIENT = 0x04;
    private const int PRF_ERASEBKGND = 0x08;
    private const int PRF_CHILDREN = 0x10;

    private static readonly ConditionalWeakTable<Form, CaptureState> States = new();

    /// <summary>全局版本序列（偶数 = 含子控件通道，奇数 = 无子控件通道；见 <see cref="NextVersion"/>）。</summary>
    private static long _version;

    private static int _captures;
    private static int _backgroundCaptures;
    private static int _unavailable;
    private static int _skipped;
    private static int _retiredDisposed;
    private static int _capturing;
    private static int _copyAllocations;
    private static int _copyReuses;

    /// <summary>真实采集次数（含子控件通道；诊断/断言）。</summary>
    internal static int CaptureCount => System.Threading.Volatile.Read(ref _captures);

    /// <summary>真实采集次数（无子控件通道；诊断/断言）。</summary>
    internal static int BackgroundCaptureCount => System.Threading.Volatile.Read(ref _backgroundCaptures);

    /// <summary>不可用次数（诊断/断言）。</summary>
    internal static int UnavailableCount => System.Threading.Volatile.Read(ref _unavailable);

    /// <summary>节流跳过次数（诊断/断言）。</summary>
    internal static int SkippedCount => System.Threading.Volatile.Read(ref _skipped);

    /// <summary>退休帧实际释放张数（诊断/断言：应约等于「采集次数 − 存活代数」）。</summary>
    internal static int RetiredDisposeCount => System.Threading.Volatile.Read(ref _retiredDisposed);

    /// <summary>当前是否处于采集（装饰层重入闸：为 true 时控件自绘留白）。</summary>
    internal static bool IsCapturing => System.Threading.Volatile.Read(ref _capturing) == 1;

    /// <summary>副本缓冲的实际分配次数（诊断/验收：应≈窗口尺寸变化次数，而非调用次数）。</summary>
    internal static int CopyAllocationCount => System.Threading.Volatile.Read(ref _copyAllocations);

    /// <summary>副本缓冲的复用次数（诊断/验收：稳态下每次调用都应命中复用）。</summary>
    internal static int CopyReuseCount => System.Threading.Volatile.Read(ref _copyReuses);

    /// <summary>采集一帧窗口背景（UI 线程；含子控件；节流 + 重入闸）。</summary>
    internal static SurfaceTextureFrame Capture(Form form) => CaptureCore(form, includeChildren: true);

    /// <summary>
    /// 采集一帧**纯背景**（UI 线程；不含子控件；与 <see cref="Capture"/> 共用节流间隔与重入闸）。
    /// <para>
    /// 语义：只有窗体的客户区背景（<c>PRF_CLIENT | PRF_ERASEBKGND</c>），不叠任何已绘制的子控件像素，
    /// 因此可直接作为「分层累加」的基底层——不会把上一次的卡面/空白洞带进来。
    /// </para>
    /// <para>返回位图仍为**源持有借用帧**；跨线程长期使用请见 <see cref="CaptureBackgroundCopy"/>。</para>
    /// </summary>
    internal static SurfaceTextureFrame CaptureBackground(Form form) => CaptureCore(form, includeChildren: false);

    /// <summary>
    /// 采集一帧纯背景并写入**按窗口复用**的自持副本（UI 线程）。
    /// <para>
    /// 分配口径：副本缓冲按窗口只保留一块，窗口尺寸变化时才换新（旧块进退休队列）。
    /// 因此调用次数不再与整窗位图分配次数挂钩（此前每次调用 new 一张整窗位图，14 MiB @2560×1440）。
    /// </para>
    /// <para>
    /// <b>所有权约定</b>：返回的 <see cref="SurfaceTextureFrame.Content"/> 由本源持有并复用，
    /// 读方**只借用、禁 Dispose、禁跨调用持有**；需要长期独立副本的读方自行拷贝。
    /// </para>
    /// </summary>
    /// <returns>可用帧（Content 为复用副本）或 Unavailable（Reason 为原因码，Content 为 null）。</returns>
    internal static SurfaceTextureFrame CaptureBackgroundCopy(Form form)
    {
        var source = CaptureBackground(form);
        if (source.Content is not Bitmap bitmap) return source;
        if (!source.Available || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return Unavailable("window-background-copy-empty");
        }

        try
        {
            var state = States.GetValue(form, static _ => new CaptureState());
            Bitmap copy;
            lock (state.Sync)
            {
                copy = state.Copy.Frame;
                if (copy is null || copy.Width != bitmap.Width || copy.Height != bitmap.Height)
                {
                    // 换缓冲：旧块进退休队列（可能仍被上一拍的读方借用），保留代数后才释放。
                    if (copy is not null) Retire(state, RetireFrame(copy));
                    copy = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppArgb);
                    state.Copy.Frame = copy;
                    System.Threading.Interlocked.Increment(ref _copyAllocations);
                }
                else
                {
                    System.Threading.Interlocked.Increment(ref _copyReuses);
                }

                using var graphics = Graphics.FromImage(copy);
                graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.DrawImageUnscaled(bitmap, 0, 0);
            }

            return source with { Content = copy, Detail = "window-background-copy" };
        }
        catch (Exception ex)
        {
            return Unavailable("window-background-copy-failed:" + ex.GetType().Name);
        }
    }

    /// <summary>清空缓存（卸载/测试）：释放缓存位图并重置版本与计数。</summary>
    internal static void Reset()
    {
        foreach (var pair in States)
        {
            var state = pair.Value;
            lock (state.Sync)
            {
                DisposeFrame(state.Window.Frame);
                DisposeFrame(state.Background.Frame);
                state.Window.Frame = null;
                state.Background.Frame = null;
                state.Copy.Frame?.Dispose();
                state.Copy.Frame = null;
                while (state.Retired.Count > 0) DisposeFrame(state.Retired.Dequeue());
            }
        }

        States.Clear();
        System.Threading.Volatile.Write(ref _capturing, 0);
        System.Threading.Volatile.Write(ref _captures, 0);
        System.Threading.Volatile.Write(ref _backgroundCaptures, 0);
        System.Threading.Volatile.Write(ref _unavailable, 0);
        System.Threading.Volatile.Write(ref _skipped, 0);
        System.Threading.Volatile.Write(ref _retiredDisposed, 0);
        System.Threading.Volatile.Write(ref _copyAllocations, 0);
        System.Threading.Volatile.Write(ref _copyReuses, 0);
        System.Threading.Interlocked.Exchange(ref _version, 0);
    }

    /// <summary>
    /// 取下一个版本号：两通道各自单调，且**跨通道永不撞号**（奇偶分道）。
    /// <para>
    /// 不能各用一套从 1 开始的计数器：引擎侧 backdrop 去重键是 <c>(version,w,h)</c>，
    /// 两通道首次采集都会得到 1，同尺寸下会让一张卡把「纯背景纹理」当成「含子控件纹理」复用。
    /// </para>
    /// </summary>
    private static long NextVersion(bool includeChildren)
    {
        var sequence = System.Threading.Interlocked.Increment(ref _version);
        return includeChildren ? sequence * 2 : sequence * 2 + 1;
    }

    /// <summary>
    /// 通知「本窗口背后内容变了」（版式/主题/尺寸无关的内容变化）：下一拍捕获必须换帧，不再等节流窗。
    /// <para>为什么必须有：旧缓存键只有尺寸/DPI/屏幕原点/时间，**没有内容版本** ⇒ 内容变了 2s 内仍复用旧帧
    /// （03 §3.2 / 判据 D）。版本与内容同源（唯一写入点在本类），捕获帧记录它取自哪一版。</para>
    /// </summary>
    /// <param name="form">窗口根（null/已释放 ⇒ 忽略）。</param>
    internal static void NotifyContentChanged(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        var state = States.GetValue(form, static _ => new CaptureState());
        System.Threading.Interlocked.Increment(ref state.ContentVersion);
    }

    /// <summary>
    /// 上一次纯背景捕获距现在多少毫秒（判据 D 的 <c>backdrop.AgeMs</c>；未捕获过 ⇒ -1，不得填 0）。
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static long LastAgeMs(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state)) return -1;
        lock (state.Sync)
        {
            return state.Background.At == 0 ? -1 : Environment.TickCount64 - state.Background.At;
        }
    }

    /// <summary>上一次纯背景捕获使用的版本（与内容版本同源；未捕获过 ⇒ 0）。</summary>
    /// <param name="form">窗口根。</param>
    internal static long LastVersion(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state)) return 0;
        lock (state.Sync)
        {
            return state.Background.Version;
        }
    }

    /// <summary>
    /// 采集帧的坐标契约（**唯一实现**）。
    /// <para>
    /// <b>口径</b>：<c>OriginX/Y</c> 与 <c>Coverage</c> 一律<b>屏幕 DIP</b>；位图（<c>Content</c>）保持
    /// <b>物理像素</b>，且像素尺寸不进帧 —— 消费方用 <c>Bitmap.Width/Height</c> 或传输层的显式像素宽高，
    /// 再按「像素 ÷ Coverage(DIP)」求 DPI 比（见 <c>SurfaceFaceGeometry.BackdropRequestPixels</c>）。
    /// </para>
    /// <para>
    /// 把物理像素写进 Coverage 会让 150% 下取样区域只剩 2/3、偏移随距离放大（2026-11-11 实机证实）。
    /// </para>
    /// </summary>
    /// <param name="clientPx">客户区尺寸（物理像素）。</param>
    /// <param name="dpi">窗口 DPI。</param>
    /// <param name="screenOriginPx">客户区左上角的屏幕坐标（物理像素）。</param>
    public static SurfaceCarrierLoc FrameGeometry(Size clientPx, int dpi, Point screenOriginPx)
    {
        var scale = SurfaceLocMath.DipsPerPixel(dpi);
        // 换算单源在 SurfaceLocMath（宿主 px + 屏幕 px 原点 → DIP 载体帧），这里不再自乘自除。
        return SurfaceLocMath.CarrierOf(
            screenOriginPx.X, screenOriginPx.Y, clientPx.Width, clientPx.Height, scale, dpi);
    }

    private static SurfaceTextureFrame CaptureCore(Form form, bool includeChildren)
    {
        var noWindow = includeChildren ? "window-not-ready" : "window-background-not-ready";
        if (form is null || form.IsDisposed || !form.IsHandleCreated) return Unavailable(noWindow);
        var size = form.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return Unavailable(includeChildren ? "window-empty" : "window-background-empty");
        }

        var state = States.GetValue(form, static _ => new CaptureState());
        var slot = includeChildren ? state.Window : state.Background;
        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        var now = Environment.TickCount64;

        // 节流键必须覆盖 FrameGeometry 的三个输入（size / dpi / 屏幕原点）：消费方按屏幕 DIP 求交，
        // 窗口只挪位置却复用旧帧，会把玻璃背景贴到旧位置——与 Coverage 写像素、Origin 写局部同族，只是藏在缓存键里。
        Point screenOriginPx;
        try
        {
            screenOriginPx = form.PointToScreen(Point.Empty);
        }
        catch (Exception ex)
        {
            return Unavailable((includeChildren ? "window-capture-failed:" : "window-background-failed:")
                + ex.GetType().Name);
        }

        if (slot.Frame is not null
            && slot.Width == size.Width && slot.Height == size.Height && slot.Dpi == dpi
            && slot.ScreenOriginPx == screenOriginPx
            && slot.ContentVersion == System.Threading.Volatile.Read(ref state.ContentVersion)
            && now - slot.At < CaptureIntervalMs)
        {
            System.Threading.Interlocked.Increment(ref _skipped);
            return slot.Frame;
        }

        if (System.Threading.Interlocked.Exchange(ref _capturing, 1) == 1)
        {
            return slot.Frame ?? Unavailable(
                includeChildren ? "capture-reentrant" : "window-background-reentrant");
        }

        try
        {
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(form.BackColor);
                var hdc = graphics.GetHdc();
                try
                {
                    // 无子控件通道：PRF_CHILDREN 会截到子控件（正被装饰层留白 ⇒ 空白洞 + 旧卡幽灵）。
                    var flags = includeChildren
                        ? (IntPtr)(PRF_CLIENT | PRF_CHILDREN | PRF_ERASEBKGND)
                        : (IntPtr)(PRF_CLIENT | PRF_ERASEBKGND);
                    SendMessage(form.Handle, WM_PRINT, hdc, flags);
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }

            // 坐标契约：Origin / Coverage 一律屏幕 DIP（位图仍是物理像素，见 FrameGeometry）。
            var geometry = FrameGeometry(size, dpi, screenOriginPx);
            var frame = new SurfaceTextureFrame(
                SurfaceTextureKind.ParentSnapshot,
                new SurfaceLightCoverage(0f, 0f, geometry.WidthDip, geometry.HeightDip),
                geometry.Dpi,
                geometry.ScreenXDip,
                geometry.ScreenYDip,
                NextVersion(includeChildren),
                bitmap,
                "bitmap",
                string.Empty,
                includeChildren ? "window-capture" : "window-background");

            // 替换缓存：旧帧进退休队列（延迟释放），不在本线程立刻 Dispose —— 后台合成可能仍持有它。
            lock (state.Sync)
            {
                if (slot.Frame is { } previous) Retire(state, previous);
                slot.Frame = frame;
                slot.Width = size.Width;
                slot.Height = size.Height;
                slot.Dpi = dpi;
                slot.ScreenOriginPx = screenOriginPx;
                // 本帧取自哪一版内容：版本与内容同源（缓存的命中条件与这里读的是同一个计数器）。
                slot.ContentVersion = System.Threading.Volatile.Read(ref state.ContentVersion);
                slot.Version = frame.Version;
                slot.At = now;
            }

            if (includeChildren)
            {
                System.Threading.Interlocked.Increment(ref _captures);
            }
            else
            {
                System.Threading.Interlocked.Increment(ref _backgroundCaptures);
            }

            return frame;
        }
        catch (Exception ex)
        {
            return Unavailable((includeChildren ? "window-capture-failed:" : "window-background-failed:")
                + ex.GetType().Name);
        }
        finally
        {
            System.Threading.Volatile.Write(ref _capturing, 0);
        }
    }

    /// <summary>退休一帧：超出保留代数才实际释放（窗口未重采时不会释放仍在借用的帧）。</summary>
    private static void Retire(CaptureState state, SurfaceTextureFrame frame)
    {
        state.Retired.Enqueue(frame);
        while (state.Retired.Count > RetiredRetention)
        {
            DisposeFrame(state.Retired.Dequeue());
        }
    }

    /// <summary>把一块待退役的位图包成帧壳（复用退休队列的代数保留规则）。</summary>
    private static SurfaceTextureFrame RetireFrame(Bitmap bitmap)
        => new(
            SurfaceTextureKind.ParentSnapshot,
            new SurfaceLightCoverage(0f, 0f, bitmap.Width, bitmap.Height),
            bitmap.HorizontalResolution > 0f ? (int)bitmap.HorizontalResolution : 96,
            0f,
            0f,
            0L,
            bitmap,
            "bitmap",
            string.Empty,
            "window-background-copy-retired");

    private static void DisposeFrame(SurfaceTextureFrame? frame)
    {
        if (frame?.Content is not IDisposable disposable) return;
        disposable.Dispose();
        System.Threading.Interlocked.Increment(ref _retiredDisposed);
    }

    private static SurfaceTextureFrame Unavailable(string reason)
    {
        System.Threading.Interlocked.Increment(ref _unavailable);
        return new SurfaceTextureFrame(
            SurfaceTextureKind.None,
            new SurfaceLightCoverage(0f, 0f, 1f, 1f),
            96, 0f, 0f, 0L, null, string.Empty, reason, "window-capture-unavailable");
    }

    private sealed class CaptureState
    {
        internal object Sync { get; } = new();

        /// <summary>含子控件缓存（<see cref="Capture"/>）。</summary>
        internal FrameSlot Window { get; } = new();

        /// <summary>无子控件缓存（<see cref="CaptureBackground"/>）。</summary>
        internal FrameSlot Background { get; } = new();

        /// <summary>已退休、尚未释放的帧（两通道共用一个额度，避免内存翻倍）。</summary>
        internal Queue<SurfaceTextureFrame> Retired { get; } = new();

        /// <summary>按窗口复用的复制缓冲（<see cref="CaptureBackgroundCopy"/>；尺寸变化才换新）。</summary>
        internal BitmapSlot Copy { get; } = new();

        /// <summary>
        /// 窗口背后内容版本（<see cref="NotifyContentChanged"/> 唯一写入，单调整体增）。
        /// <para>进入缓存键：内容变了就必须换帧，否则玻璃里是「上一个内容状态」的背景
        /// （旧键只有尺寸/DPI/屏幕原点/2s，内容变化被节流吞掉）。</para>
        /// </summary>
        internal long ContentVersion;
    }

    private sealed class FrameSlot
    {
        internal SurfaceTextureFrame? Frame;
        internal int Width;
        internal int Height;
        internal int Dpi;

        /// <summary>采集时客户区左上角的屏幕坐标（物理像素）：<see cref="FrameGeometry"/> 的第三个输入，必须参与节流键。</summary>
        internal Point ScreenOriginPx;

        /// <summary>本帧捕获时使用的内容版本（与 <see cref="CaptureState.ContentVersion"/> 同源）。</summary>
        internal long ContentVersion;

        /// <summary>本帧的位图版本号（<see cref="SurfaceTextureFrame.Version"/> 的留存副本，供 Info 上报）。</summary>
        internal long Version;
        internal long At;
    }

    private sealed class BitmapSlot
    {
        internal Bitmap? Frame;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
