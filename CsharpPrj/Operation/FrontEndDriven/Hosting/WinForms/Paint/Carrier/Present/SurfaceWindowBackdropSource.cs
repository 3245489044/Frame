#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.Frame.Capture;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 窗口级背板来源（**唯一 producer**）：背板 = **声明页场**，不采控件树、不依赖 <c>WM_PRINT</c>。
/// <para>
/// <b>为什么必须这样定义</b>：背板的语义是「该层**之下**的像素」。控件树里既有该层之上的控件、
/// 也有由控件自己绘制的像素（属性面 A=255 / 平台原生），把它们采进背板就等于同一像素两个写者——
/// 背景板里出现按钮、按钮再由控件画一次、并随几何变化出现重影。声明页场是唯一「与控件无关」的
/// 下层像素事实，因此成为唯一来源。
/// </para>
/// <para>
/// <b>内容态</b>：背板属于低频背景还是可折射内容，由 <see cref="SurfaceBackdropContentClassifier"/> 单点给出——
/// 证据取的是**同一张背板位图**上的采样差分与相邻采样对的细节占比（不采控件树，故没有「控件落笔数」这类输入）。
/// 细节充足 ⇒ <see cref="SurfaceTextureFrame.ContentState"/> 为 <c>Present</c>（保留折射/色散）；
/// 结构不足 ⇒ <c>LowFrequency</c>（只保留 blur）；零差分 ⇒ <c>Flat</c>。
/// 页场缺失/尺寸不符 ⇒ 显式 <see cref="SurfaceTextureFrame.Unavailable"/>（带 <c>pagefield=</c> 事实），
/// 不伪造像素、不拿页底色冒充页场。
/// </para>
/// <para>
/// <b>生命周期</b>：<see cref="SurfaceTextureFrame.Content"/> 是**本类持有的副本**（页场位图属于帧快照，
/// 会随代次回收）；替换新帧时旧帧进入退休队列保留 <see cref="CapturePassPolicy"/> 声明的代数再释放，
/// 避免后台合成线程读到已释放位图。
/// </para>
/// <para>
/// <b>开销</b>：只在 (客户区尺寸, DPI, 屏幕原点, 内容版本, 页场引用) 任一变化时重建；重建 = 一次整窗拷贝
/// + 一次跨步差分抽样。没有 UI 线程 <c>WM_PRINT</c>、没有控件遍历、没有切片状态机。
/// </para>
/// </summary>
internal static class SurfaceWindowBackdropSource
{
    /// <summary>
    /// 采集推进策略（**数值单源 = 帧内核**）：退休代数/采样上限都在
    /// <see cref="CapturePassPolicy"/>；本类只注入域节拍（窗口刷新间隔），不再自持常量。
    /// </summary>
    private static readonly CapturePassPolicy Policy =
        CapturePassPolicy.ForInterval(Share.SurfacePaint.Hosting.SurfacePaintSession.BackdropRefreshMs);

    /// <summary>采集间隔（毫秒；与内核策略同源，禁第二份常量）。</summary>
    internal static int CaptureIntervalMs => Policy.IntervalMs;

    private static readonly ConditionalWeakTable<Form, CaptureState> States = new();

    /// <summary>帧版本序列（单一来源；只服务缓存键与引擎帧 token）。</summary>
    private static long _version;

    /// <summary>页场差分采样的目标点数（跨步取整后不超过它）。</summary>
    private const int SampleBudget = 4096;

    /// <summary>颜色差阈值（B+G+R 绝对差之和；与页底色比较，用于证明页场层真的落成像素）。</summary>
    private const int ColorDelta = 6;

    /// <summary>
    /// 当前是否处于采集（历史重入闸）。
    /// <para>本来源不执行任何同步绘制，结构上不存在重入；保留该成员是为了让既有调用点保持「显式判据」形态，
    /// 恒为 false 即「永远不会重入」这一事实本身。</para>
    /// </summary>
    internal static bool IsCapturing => false;

    /// <summary>采集一帧背板（UI 线程；变化驱动，无切片）。</summary>
    /// <param name="form">窗口根。</param>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form) => Drive(form);

    /// <summary>清空缓存（卸载/测试）：释放缓存位图并重置版本。</summary>
    internal static void Reset()
    {
        foreach (var pair in States)
        {
            var state = pair.Value;
            lock (state.Sync)
            {
                DisposeFrame(state.Content.Frame);
                state.Content.Frame = null;
                DisposeFrame(state.Content.Failure);
                state.Content.Failure = null;
                state.Content.PageFieldRef = null;
                state.Retired.Clear();
            }
        }

        States.Clear();
        Interlocked.Exchange(ref _version, 0);
    }

    /// <summary>
    /// 通知「本窗口背后内容变了」（版式/主题/尺寸无关的内容变化）：下一拍重建，不再命中缓存。
    /// <para>缓存键含内容版本；版本与内容同源（唯一写入点在本类）。</para>
    /// </summary>
    /// <param name="form">窗口根（null/已释放 ⇒ 忽略）。</param>
    internal static void NotifyContentChanged(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        var state = States.GetValue(form, static _ => new CaptureState());
        Interlocked.Increment(ref state.ContentVersion);
    }

    /// <summary>
    /// 让**所有**窗口的内容版本前移（壁纸/主题切换：玻璃不得继续折射旧背景）。
    /// </summary>
    internal static void NotifyAllContentChanged()
    {
        foreach (var pair in States)
        {
            if (pair.Key.IsDisposed) continue;
            Interlocked.Increment(ref pair.Value.ContentVersion);
        }
    }

    /// <summary>
    /// 上一次背板帧距现在多少毫秒（未产出过 ⇒ -1，不得填 0）。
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

    /// <summary>上一次背板帧使用的版本（与内容版本同源；未产出过 ⇒ 0）。</summary>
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
    /// 当前**背板事实**（只读投影；不做任何采集推进）。
    /// <para>复用拍必须读这里：背板事实的唯一 producer 是本类，复用拍不重建，但「沿用」仍要交付源此刻的事实。</para>
    /// <para>未产出过 ⇒ <see cref="SurfaceTextureFrame.Unavailable"/>（显式不可用，不是 null、不是 0）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static SurfaceTextureFrame Current(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state))
        {
            return SurfaceTextureFrame.Unavailable;
        }

        lock (state.Sync)
        {
            return state.Content.Frame ?? state.Content.Failure ?? SurfaceTextureFrame.Unavailable;
        }
    }

    /// <summary>
    /// 当前**声明页场**位图（只读借用；与上屏合成同一张图）。
    /// <para>用途：属性面磨砂可退到页场做低通采样——这是「磨砂页场」而不是「磨砂内容」。</para>
    /// <para>借用期：只在下一次刷新前有效，调用方必须同步采样完。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static Bitmap? CurrentPageField(Form? form)
    {
        if (form is null || form.IsDisposed) return null;
        return SurfaceRefreshHost.LookupSnapshot(form).Snapshot?.PageField;
    }

    /// <summary>
    /// 帧的坐标契约（**唯一实现**）。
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

    /// <summary>
    /// 背板主驱动：缓存命中 → 返帧；否则按「页底 + 声明页场」重建一帧。
    /// <para>缓存键 = 客户区尺寸 / DPI / 屏幕原点 / 内容版本 / 页场位图引用（同屏同代只拷贝一次）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    private static SurfaceTextureFrame Drive(Form form)
    {
        if (form is null || form.IsDisposed || !form.IsHandleCreated)
        {
            return BuildUnavailable(SurfaceCaptureReason.NotReady);
        }

        var size = form.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return BuildUnavailable(SurfaceCaptureReason.EmptyWindow);
        }

        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        Point origin;
        try
        {
            origin = form.PointToScreen(Point.Empty);
        }
        catch (Exception ex)
        {
            return BuildUnavailable(SurfaceCaptureReason.GeometryFailed, ex);
        }

        var state = States.GetValue(form, static _ => new CaptureState());
        var now = Environment.TickCount64;
        var contentVersion = Volatile.Read(ref state.ContentVersion);
        var pageField = ResolvePageField(form, size, out var pageFieldState);

        lock (state.Sync)
        {
            var slot = state.Content;
            if (slot.At != 0
                && slot.Width == size.Width && slot.Height == size.Height && slot.Dpi == dpi
                && slot.ScreenOriginPx == origin
                && slot.ContentVersionAt == contentVersion
                && ReferenceEquals(slot.PageFieldRef, pageField))
            {
                return slot.Frame ?? slot.Failure ?? SurfaceTextureFrame.Unavailable;
            }
        }

        if (pageField is null)
        {
            // 页场本拍不可用（引擎端口未就绪 / 尺寸不符）：**不要**把已经产出的好帧换成失败帧。
            // 玻璃必须始终有可采样的下层像素；暖机期丢成 Unavailable 会让玻璃槽直接退成实心面，
            // 且后续输入等价跳过会把这个「无背景」形态永久留在屏上。
            lock (state.Sync)
            {
                var previous = state.Content.Frame;
                if (previous is not null
                    && previous.Content is Bitmap previousBitmap
                    && previousBitmap.Width == size.Width && previousBitmap.Height == size.Height
                    && previous.Dpi == dpi)
                {
                    return previous;
                }
            }

            // 页场缺失/尺寸不符：显式不可用（不拿页底色冒充页场，也不用上帧假装本拍有像素）。
            var missing = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Of(SurfaceCaptureReason.ContentEmpty),
                0, 0, 0, 0, 0, 0, string.Empty, 0, 0, 0)
            {
                PageField = pageFieldState,
                PageDiffering = -1,
            };
            return StoreFailure(state, size, dpi, origin, contentVersion, now, null, Build(missing));
        }

        Bitmap? bitmap = null;
        try
        {
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                // 页底 L0：不透明页色（落笔单源 = 声明页色）。页场是透明叠加层，未覆盖处必须由它承接。
                graphics.CompositingMode = CompositingMode.SourceCopy;
                using (var brush = new SolidBrush(form.BackColor))
                {
                    graphics.FillRectangle(brush, 0, 0, size.Width, size.Height);
                }

                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                graphics.DrawImageUnscaled(pageField, 0, 0);
            }

            var stride = StrideOf(size.Width, size.Height);
            var evidence = SampleBackdrop(bitmap, form.BackColor, stride);
            var samples = SampleCount(size.Width, size.Height, stride);

            // 判定与内容态同源：同一张表给出「能不能交付」与「该摘哪些光学项」。
            var verdict = SurfaceBackdropContentClassifier.Classify(evidence);

            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Token(verdict.Verdict, verdict.Reason),
                0, 0, 0, 0, 0, 0, string.Empty, samples, 0, 0)
            {
                PageField = pageFieldState,
                PageDiffering = evidence.Differing,
            };

            if (!SurfaceBackdropCodes.IsSuccess(verdict.Verdict))
            {
                bitmap.Dispose();
                bitmap = null;
                return StoreFailure(state, size, dpi, origin, contentVersion, now, pageField,
                    Build(facts) with { ContentState = verdict.Content });
            }

            // 坐标契约：Origin / Coverage 一律屏幕 DIP（位图仍是物理像素，见 FrameGeometry）。
            var geometry = FrameGeometry(size, dpi, origin);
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
                facts.Format())
            {
                // 内容事实单写者：与采集判定同一张表（低频 ⇒ 保留 blur，帧仍可交付像素）。
                ContentState = verdict.Content,
            };

            lock (state.Sync)
            {
                var slot = state.Content;
                if (slot.Frame is { } previous) Retire(state, previous);
                DisposeFrame(slot.Failure);
                slot.Frame = frame;
                slot.Failure = null;
                slot.Width = size.Width;
                slot.Height = size.Height;
                slot.Dpi = dpi;
                slot.ScreenOriginPx = origin;
                slot.ContentVersionAt = contentVersion;
                slot.PageFieldRef = pageField;
                slot.Version = frame.Version;
                slot.At = now;
            }

            return frame;
        }
        catch (Exception ex)
        {
            bitmap?.Dispose();
            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Token(SurfaceCaptureVerdict.Unavailable, SurfaceCaptureReason.Failed),
                0, 0, 0, 0, 0, 1, ex.GetType().Name, 0, 0, 0);
            return StoreFailure(state, size, dpi, origin, contentVersion, now, null, Build(facts));
        }
    }

    /// <summary>
    /// 取本窗口的**声明页场**（真实像素层）。
    /// <para>来源 = 帧生产已产出的 <c>SurfaceFrameSnapshot.PageField</c>（与上屏合成同一张图）；
    /// 只读借用，复制在一次同步调用内完成，不跨代次持有。</para>
    /// <para>为什么不用 <c>form.BackColor</c> 代替：那只是**不透明页色**，会把页场渐变/径向光/丝带整层抹平
    /// （<c>blur(flat)=flat</c> 的成因）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="size">客户区像素尺寸（与页场位图必须一致）。</param>
    /// <param name="state">来源事实：<c>applied</c> / <c>absent</c> / <c>no-host</c> / <c>size-mismatch</c>。</param>
    private static Bitmap? ResolvePageField(Form form, Size size, out string state)
    {
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot?.PageField is not { } pageField)
        {
            state = SurfaceReasonCode.PageFieldText(
                lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost
                    ? SurfacePageFieldState.NoHost
                    : SurfacePageFieldState.Absent);
            return null;
        }

        if (pageField.Width != size.Width || pageField.Height != size.Height)
        {
            state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.SizeMismatch);
            return null;
        }

        state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.Applied);
        return pageField;
    }

    /// <summary>不可用帧的构造（载荷为空、原因码显式）。</summary>
    private static SurfaceTextureFrame Build(SurfaceBackdropFacts facts)
        => new(
            SurfaceTextureKind.None,
            new SurfaceLightCoverage(0f, 0f, 1f, 1f),
            96,
            0f,
            0f,
            0L,
            null,
            string.Empty,
            SurfaceSourceStateRules.TokenUnavailable,
            facts.Format());

    /// <summary>就绪/几何类早期退出：不携带页场事实（还没走到分层）。</summary>
    private static SurfaceTextureFrame BuildUnavailable(SurfaceCaptureReason reason, Exception? error = null)
        => Build(new SurfaceBackdropFacts(
            SurfaceBackdropCodes.Of(reason),
            0, 0, 0, 0, 0, error is null ? 0 : 1, error?.GetType().Name ?? string.Empty, 0, 0, 0));

    /// <summary>写入失败帧（不覆盖上一张成功帧：玻璃继续用已知正确的像素，失败事实可读）。</summary>
    private static SurfaceTextureFrame StoreFailure(
        CaptureState state, Size size, int dpi, Point origin, long contentVersion, long now,
        Bitmap? pageField, SurfaceTextureFrame failure)
    {
        lock (state.Sync)
        {
            var slot = state.Content;
            DisposeFrame(slot.Failure);
            slot.Failure = failure;
            slot.Width = size.Width;
            slot.Height = size.Height;
            slot.Dpi = dpi;
            slot.ScreenOriginPx = origin;
            slot.ContentVersionAt = contentVersion;
            slot.PageFieldRef = pageField;
            slot.At = now;
        }

        return failure;
    }

    /// <summary>把上一帧放进退休队列（消费方可能仍持有借用位图）。</summary>
    private static void Retire(CaptureState state, SurfaceTextureFrame frame)
    {
        state.Retired.Push(frame);
    }

    /// <summary>释放帧载荷（只释放本类克隆的位图）。</summary>
    private static void DisposeFrame(SurfaceTextureFrame? frame)
    {
        if (frame?.Content is Image image) image.Dispose();
    }

    private static long NextVersion() => Interlocked.Increment(ref _version);

    /// <summary>跨步长度：使采样点数不超过 <see cref="SampleBudget"/>（下限 1 像素）。</summary>
    private static int StrideOf(int width, int height)
    {
        var area = Math.Max(1L, (long)width * height);
        var stride = (int)Math.Sqrt(area / (double)SampleBudget);
        return Math.Max(1, stride);
    }

    private static int SampleCount(int width, int height, int stride)
        => ((width + stride - 1) / stride) * ((height + stride - 1) / stride);

    /// <summary>
    /// 背板结构证据的**唯一采集点**（一次遍历同时产出差分与细节）。
    /// <para><c>Differing</c> = 相对不透明页色有差分的采样点数（&gt;0 = 页场真的落成了像素）；
    /// <c>Pairs/Detailed</c> = 相邻采样对中色彩跳变超过
    /// <see cref="SurfaceBackdropContentClassifier.DetailDelta"/> 的比例（&gt;0 = 有可折射的方向性结构）。</para>
    /// <para>逐行拷贝后跨步比较，避免 <c>GetPixel</c> 的逐点开销（整窗 GetPixel 是毫秒级放大点）。
    /// 纵向比较复用一条采样行缓冲，开销与旧的纯差分统计同阶。</para>
    /// </summary>
    private static SurfaceContentEvidence SampleBackdrop(Bitmap bitmap, Color pageBase, int stride)
    {
        var differing = 0;
        var pairs = 0;
        var detailed = 0;
        var rowBytes = bitmap.Width * 4;
        var row = new byte[rowBytes];
        var previous = new byte[rowBytes];
        var hasPrevious = false;
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < bitmap.Height; y += stride)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, rowBytes);

                for (var x = 0; x < bitmap.Width; x += stride)
                {
                    var index = x * 4;
                    var delta = Math.Abs(row[index] - pageBase.B)
                                + Math.Abs(row[index + 1] - pageBase.G)
                                + Math.Abs(row[index + 2] - pageBase.R);
                    if (delta > ColorDelta) differing++;
                }

                for (var x = 0; x + stride < bitmap.Width; x += stride)
                {
                    pairs++;
                    if (PixelDelta(row, x, x + stride) > SurfaceBackdropContentClassifier.DetailDelta) detailed++;
                }

                if (hasPrevious)
                {
                    for (var x = 0; x < bitmap.Width; x += stride)
                    {
                        pairs++;
                        if (PixelDelta(previous, row, x) > SurfaceBackdropContentClassifier.DetailDelta) detailed++;
                    }
                }

                // 交换缓冲：下一采样行写入旧 previous，本行成为纵向比较基准。
                (previous, row) = (row, previous);
                hasPrevious = true;
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return new SurfaceContentEvidence(differing, pairs, detailed);
    }

    /// <summary>同一行内两个采样像素的 B+G+R 绝对差之和。</summary>
    private static int PixelDelta(byte[] row, int left, int right)
        => Math.Abs(row[left * 4] - row[right * 4])
           + Math.Abs(row[left * 4 + 1] - row[right * 4 + 1])
           + Math.Abs(row[left * 4 + 2] - row[right * 4 + 2]);

    /// <summary>两条采样行在同一列上的 B+G+R 绝对差之和。</summary>
    private static int PixelDelta(byte[] first, byte[] second, int x)
        => Math.Abs(first[x * 4] - second[x * 4])
           + Math.Abs(first[x * 4 + 1] - second[x * 4 + 1])
           + Math.Abs(first[x * 4 + 2] - second[x * 4 + 2]);

    private sealed class CaptureState
    {
        internal object Sync { get; } = new();

        /// <summary>背板缓存（<see cref="CaptureContentLayer"/>）。</summary>
        internal FrameSlot Content { get; } = new();

        /// <summary>已退休、尚未释放的帧（代际保留；释放即出口，可计数）。</summary>
        internal RetirementQueue<SurfaceTextureFrame> Retired { get; } = new(Policy, DisposeFrame);

        /// <summary>
        /// 窗口背后内容版本（<see cref="NotifyContentChanged"/> 唯一写入，单调递增）。
        /// <para>进入缓存键：内容变了就必须重建，否则玻璃里是「上一个内容状态」的背景。</para>
        /// </summary>
        internal long ContentVersion;
    }

    private sealed class FrameSlot
    {
        internal SurfaceTextureFrame? Frame;

        /// <summary>最近一次判定为不可用的帧（带原因码与结构事实；缓存命中时复用它回答「为什么」）。</summary>
        internal SurfaceTextureFrame? Failure;

        internal int Width;
        internal int Height;
        internal int Dpi;

        /// <summary>采集时客户区左上角的屏幕坐标（物理像素）：<see cref="FrameGeometry"/> 的第三个输入。</summary>
        internal Point ScreenOriginPx;

        /// <summary>本帧捕获时使用的内容版本（与 <see cref="CaptureState.ContentVersion"/> 同源）。</summary>
        internal long ContentVersionAt;

        /// <summary>本帧所依赖的声明页场位图引用（引用变 = 页场被重产 ⇒ 必须重建）。</summary>
        internal Bitmap? PageFieldRef;

        /// <summary>本帧的位图版本号（<see cref="SurfaceTextureFrame.Version"/> 的留存副本，供 Info 上报）。</summary>
        internal long Version;
        internal long At;
    }
}



