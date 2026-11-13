#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 窗口级背板采集（**唯一 producer**）：每窗口 ≤1 次/2s，产出 <see cref="SurfaceTextureFrame"/>（ParentSnapshot）。
/// <para>
/// <b>采样内容</b> = 页背景 + **非玻璃控件的内容层**（文字/色块），玻璃卡自身的像素被排除。
/// 为什么必须含内容：对平坦渐变做 blur/refract/dispersion 的结果仍是平坦——参考图的玻璃感来自背后压着内容，
/// 只采「不含子控件的纯窗口背景」会让三个效应全部退化为恒等变换（05 文档 R1）。
/// </para>
/// <para>
/// <b>自采样防护</b>（唯一处）：<see cref="SkinDecorator.IsGlassSurface"/> 为真的控件不落自己的像素，
/// 但仍递归其子控件——文字是卡片的子控件，必须进背板；卡面已由合成层落笔，再采进来就是幽灵。
/// </para>
/// <para>
/// <b>采样时机</b>：<c>WM_PRINT</c> 在采集瞬间同步重画内容层，取的是控件**当前属性状态**，不是屏幕上的旧帧；
/// 节流窗（<see cref="CaptureIntervalMs"/>）决定它与屏幕的**最大年龄**，不是内容正确性。
/// </para>
/// <para>
/// <b>可判定降级</b>：失败/不可得一律返回 <see cref="SurfaceTextureFrame.Unavailable"/> 并携带原因码，
/// 绝不回落到「纯背景也当成功」——那正是旧症状。帧的 <c>Detail</c> 是内容来源事实
/// （<c>window-content;controls=N;excluded=M;failed=K</c>），日志 <c>surface.backdrop.sample</c> 原样上报。
/// </para>
/// <para>
/// <b>生命周期</b>：<see cref="SurfaceTextureFrame.Content"/> 是**源持有的借用位图**（发布后不再写入）。
/// 源替换帧时不立即 Dispose 旧位图，而是把它放进「退休队列」保留
/// <see cref="RetiredRetention"/> 代再释放（2s 节流下 ≥4s 宽限），
/// 避免后台合成线程读到已释放位图。需要与源缓存解耦的读方改用 <see cref="CaptureContentLayerCopy"/>。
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

    private static readonly ConditionalWeakTable<Form, CaptureState> States = new();

    /// <summary>帧版本序列（单一采集通道；只服务缓存键与引擎帧 token）。</summary>
    private static long _version;

    private static int _contentCaptures;
    private static int _unavailable;
    private static int _skipped;
    private static int _retiredDisposed;
    private static int _capturing;
    private static int _copyAllocations;
    private static int _copyReuses;

    /// <summary>内容层采样次数（诊断/断言）。</summary>
    internal static int ContentCaptureCount => System.Threading.Volatile.Read(ref _contentCaptures);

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

    /// <summary>
    /// 采集一帧**内容层**（UI 线程；节流 + 重入闸）：页背景 + 非玻璃控件内容，排除玻璃卡自身。
    /// <para>返回位图仍为**源持有借用帧**；跨线程长期使用请见 <see cref="CaptureContentLayerCopy"/>。</para>
    /// </summary>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form) => CaptureContentCore(form);

    /// <summary>
    /// 采集一帧内容层并写入**按窗口复用**的自持副本（UI 线程）。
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
    internal static SurfaceTextureFrame CaptureContentLayerCopy(Form form)
    {
        var source = CaptureContentLayer(form);
        if (source.Content is not Bitmap bitmap) return source;
        if (!source.Available || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return Unavailable("window-content-copy-empty");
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

            return source with { Content = copy, Detail = "window-content-copy" };
        }
        catch (Exception ex)
        {
            return Unavailable("window-content-copy-failed:" + ex.GetType().Name);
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
                DisposeFrame(state.Content.Frame);
                state.Content.Frame = null;
                state.Copy.Frame?.Dispose();
                state.Copy.Frame = null;
                while (state.Retired.Count > 0) DisposeFrame(state.Retired.Dequeue());
            }
        }

        States.Clear();
        System.Threading.Volatile.Write(ref _capturing, 0);
        System.Threading.Volatile.Write(ref _contentCaptures, 0);
        System.Threading.Volatile.Write(ref _unavailable, 0);
        System.Threading.Volatile.Write(ref _skipped, 0);
        System.Threading.Volatile.Write(ref _retiredDisposed, 0);
        System.Threading.Volatile.Write(ref _copyAllocations, 0);
        System.Threading.Volatile.Write(ref _copyReuses, 0);
        System.Threading.Interlocked.Exchange(ref _version, 0);
    }

    /// <summary>取下一个版本号（单通道单调递增）。</summary>
    private static long NextVersion() => System.Threading.Interlocked.Increment(ref _version);

    /// <summary>
    /// 通知「本窗口背后内容变了」（版式/主题/尺寸无关的内容变化）：下一拍捕获必须换帧，不再等节流窗。
    /// <para>为什么必须有：缓存键只含尺寸/DPI/屏幕原点/时间，**没有内容版本** ⇒ 内容变了 2s 内仍复用旧帧。
    /// 版本与内容同源（唯一写入点在本类），捕获帧记录它取自哪一版。</para>
    /// </summary>
    /// <param name="form">窗口根（null/已释放 ⇒ 忽略）。</param>
    internal static void NotifyContentChanged(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        var state = States.GetValue(form, static _ => new CaptureState());
        System.Threading.Interlocked.Increment(ref state.ContentVersion);
    }

    /// <summary>
    /// 上一次内容层捕获距现在多少毫秒（判据 D 的 <c>backdrop.AgeMs</c>；未捕获过 ⇒ -1，不得填 0）。
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static long LastAgeMs(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state)) return -1;
        lock (state.Sync)
        {
            return state.Content.At == 0 ? -1 : Environment.TickCount64 - state.Content.At;
        }
    }

    /// <summary>上一次内容层捕获使用的版本（与内容版本同源；未捕获过 ⇒ 0）。</summary>
    /// <param name="form">窗口根。</param>
    internal static long LastVersion(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state)) return 0;
        lock (state.Sync)
        {
            return state.Content.Version;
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

    private static SurfaceTextureFrame CaptureContentCore(Form form)
    {
        if (form is null || form.IsDisposed || !form.IsHandleCreated)
        {
            return Unavailable("window-content-not-ready");
        }

        var size = form.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return Unavailable("window-content-empty-window");
        }

        var state = States.GetValue(form, static _ => new CaptureState());
        var slot = state.Content;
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
            return Unavailable("window-content-failed:" + ex.GetType().Name);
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
            return slot.Frame ?? Unavailable("content-capture-reentrant");
        }

        Bitmap? bitmap = null;
        try
        {
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            var pass = new ContentPass();
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(form.BackColor);
                var hdc = graphics.GetHdc();
                try
                {
                    // ① 页背景只写一次：底色已由 graphics.Clear 铺好，WM_PRINT 只画客户区
                    // （旧实现再带 PRF_ERASEBKGND 会把同一片像素擦第二遍）。
                    SendMessage(form.Handle, WM_PRINT, hdc, (IntPtr)PRF_CLIENT);
                    // ② 内容层：排除玻璃卡自身、保留其子内容（自采样防护的唯一处）。
                    PaintChildren(hdc, form, form, new Rectangle(Point.Empty, size), ref pass);
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }

            // 可判定降级：内容层一个控件都没落成、且失败数非零 ⇒ 本拍**没有**可信背板。
            // 不得把刚铺好的纯背景当成功返回（那正是「平坦背景」旧症状）。
            if (pass.Painted == 0 && pass.Failed > 0)
            {
                bitmap.Dispose();
                bitmap = null;
                return Unavailable("window-content-failed:" + pass.Failed + "-controls");
            }

            var detail = pass.Painted == 0
                ? "window-content-empty"
                : pass.Failed == 0
                    ? "window-content"
                    : "window-content-partial";
            detail += ";controls=" + pass.Painted + ";excluded=" + pass.Excluded;
            if (pass.Failed > 0) detail += ";failed=" + pass.Failed + ":" + pass.FirstFailure;

            // 坐标契约：Origin / Coverage 一律屏幕 DIP（位图仍是物理像素，见 FrameGeometry）。
            var geometry = FrameGeometry(size, dpi, screenOriginPx);
            var frame = new SurfaceTextureFrame(
                SurfaceTextureKind.ParentSnapshot,
                new SurfaceLightCoverage(0f, 0f, geometry.WidthDip, geometry.HeightDip),
                geometry.Dpi,
                geometry.ScreenXDip,
                geometry.ScreenYDip,
                NextVersion(),
                bitmap,
                "bitmap",
                string.Empty,
                detail);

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

            System.Threading.Interlocked.Increment(ref _contentCaptures);
            return frame;
        }
        catch (Exception ex)
        {
            bitmap?.Dispose();
            return Unavailable("window-content-failed:" + ex.GetType().Name);
        }
        finally
        {
            System.Threading.Volatile.Write(ref _capturing, 0);
        }
    }

    /// <summary>
    /// 按屏幕叠放顺序把子控件的内容层落进背板（页背景已由调用方铺好）。
    /// <para>排除规则：<see cref="SkinDecorator.IsGlassSurface"/> 为真 ⇒ 不画它自己的像素，但递归其子控件。</para>
    /// <para>单个控件失败不拖垮整帧：失败数进 <see cref="ContentPass.Failed"/>，最终由帧事实决定是否降级。</para>
    /// </summary>
    /// <param name="hdc">背板位图的设备上下文（设备像素 = 窗体客户区物理像素）。</param>
    /// <param name="form">窗口根（坐标基准）。</param>
    /// <param name="parent">当前父容器。</param>
    /// <param name="clip">父级可见裁剪（窗体客户区物理像素）。</param>
    /// <param name="pass">本次采集的计数事实。</param>
    private static void PaintChildren(IntPtr hdc, Form form, Control parent, Rectangle clip, ref ContentPass pass)
    {
        var children = parent.Controls;
        // Controls[0] 是 z 序最前；背板要按屏幕上「谁压在谁上面」落笔 ⇒ 从最底（末项）往前画。
        for (var index = children.Count - 1; index >= 0; index--)
        {
            var child = children[index];
            if (child is null || child.IsDisposed || !child.Visible || !child.IsHandleCreated) continue;
            if (child.Width <= 0 || child.Height <= 0) continue;

            Point origin;
            try
            {
                // 用屏幕坐标换算而不是累加 Location：滚动容器/嵌套容器的显示偏移都由此一次算对。
                origin = form.PointToClient(child.PointToScreen(Point.Empty));
            }
            catch (Exception ex)
            {
                pass.Failed++;
                pass.FirstFailure ??= ex.GetType().Name;
                continue;
            }

            var visible = Rectangle.Intersect(clip, new Rectangle(origin, child.ClientSize));
            if (visible.Width <= 0 || visible.Height <= 0) continue;

            if (SkinDecorator.IsGlassSurface(child))
            {
                // 自采样防护：玻璃卡自身不入背板；文字等子控件仍要进（它们不是玻璃面）。
                pass.Excluded++;
                PaintChildren(hdc, form, child, visible, ref pass);
                continue;
            }

            try
            {
                PrintControl(hdc, child, origin, visible);
                pass.Painted++;
            }
            catch (Exception ex)
            {
                pass.Failed++;
                pass.FirstFailure ??= ex.GetType().Name;
            }

            PaintChildren(hdc, form, child, visible, ref pass);
        }
    }

    /// <summary>
    /// 把一个控件的**自身**内容画进背板（不含子控件：子控件由 <see cref="PaintChildren"/> 递归处理）。
    /// <para>用 <c>SaveDC/RestoreDC</c> 隔离视口原点与裁剪，避免逐控件状态互相污染。</para>
    /// </summary>
    /// <param name="hdc">背板位图的设备上下文。</param>
    /// <param name="control">目标控件（有句柄、可见、未释放）。</param>
    /// <param name="origin">控件客户区左上角在窗体客户区中的物理像素坐标。</param>
    /// <param name="visible">祖先可见裁剪（窗体客户区物理像素）。</param>
    private static void PrintControl(IntPtr hdc, Control control, Point origin, Rectangle visible)
    {
        var saved = SaveDC(hdc);
        if (saved == 0) throw new InvalidOperationException("content-capture-save-dc");

        try
        {
            // 视口原点移到控件左上：逻辑 (0,0,w,h) 即控件自身矩形，WM_PRINT 按客户区坐标绘制。
            SetViewportOrgEx(hdc, origin.X, origin.Y, IntPtr.Zero);
            IntersectClipRect(hdc, 0, 0, control.Width, control.Height);
            IntersectClipRect(
                hdc, visible.X - origin.X, visible.Y - origin.Y,
                visible.Right - origin.X, visible.Bottom - origin.Y);
            SendMessage(control.Handle, WM_PRINT, hdc, (IntPtr)(PRF_CLIENT | PRF_ERASEBKGND));
        }
        finally
        {
            RestoreDC(hdc, saved);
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
            "window-content-copy-retired");

    private static void DisposeFrame(SurfaceTextureFrame? frame)
    {
        if (frame?.Content is not IDisposable disposable) return;
        disposable.Dispose();
        System.Threading.Interlocked.Increment(ref _retiredDisposed);
    }

    /// <summary>
    /// 显式不可用：<c>Detail</c> 必须携带**原因码**（日志只投影 Detail，不带 Reason），
    /// 否则降级看起来与「采到了平坦背景」无法区分。
    /// </summary>
    private static SurfaceTextureFrame Unavailable(string reason)
    {
        System.Threading.Interlocked.Increment(ref _unavailable);
        return new SurfaceTextureFrame(
            SurfaceTextureKind.None,
            new SurfaceLightCoverage(0f, 0f, 1f, 1f),
            96, 0f, 0f, 0L, null, string.Empty, reason, "window-capture-unavailable:" + reason);
    }

    /// <summary>内容层采集的计数事实（是否落成、排除了几个玻璃面、失败几个）。</summary>
    private struct ContentPass
    {
        /// <summary>真正落成像素的非玻璃控件数。</summary>
        internal int Painted;

        /// <summary>被自采样防护排除的玻璃面数（其子控件仍递归）。</summary>
        internal int Excluded;

        /// <summary>单个控件落笔失败数（含坐标换算失败）。</summary>
        internal int Failed;

        /// <summary>首个失败的原因（异常类型名；用于帧 Detail 的归因，不逐控件刷日志）。</summary>
        internal string? FirstFailure;
    }

    private sealed class CaptureState
    {
        internal object Sync { get; } = new();

        /// <summary>内容层缓存（<see cref="CaptureContentLayer"/>）。</summary>
        internal FrameSlot Content { get; } = new();

        /// <summary>已退休、尚未释放的帧（避免内存翻倍）。</summary>
        internal Queue<SurfaceTextureFrame> Retired { get; } = new();

        /// <summary>按窗口复用的复制缓冲（<see cref="CaptureContentLayerCopy"/>；尺寸变化才换新）。</summary>
        internal BitmapSlot Copy { get; } = new();

        /// <summary>
        /// 窗口背后内容版本（<see cref="NotifyContentChanged"/> 唯一写入，单调整体增）。
        /// <para>进入缓存键：内容变了就必须换帧，否则玻璃里是「上一个内容状态」的背景。</para>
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

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SaveDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int RestoreDC(IntPtr hdc, int savedDc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SetViewportOrgEx(IntPtr hdc, int x, int y, IntPtr previousOrigin);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);
}
