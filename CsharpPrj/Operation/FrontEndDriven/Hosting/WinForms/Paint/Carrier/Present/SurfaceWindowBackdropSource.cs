#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Hosting.Backdrop;
using Modules.Frameworks.Frame.Capture;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 窗口级背板来源（**唯一 producer**）：来源由声明决定——页场、父面板合成或整窗合成。
/// <para>
/// <b>为什么允许控件树</b>：背板语义是「该层**之下**的像素」。只取页场会让非玻璃内容（文字/色块/面板底）
/// 完全不进背板，玻璃只能拿到平坦页场；而盲目整树采集又会把玻璃面自身与前景控件采进来，产生同一像素
/// 两个写者。本实现按声明取值，并在控件树路径中**排除玻璃面及其子树**（<see cref="SkinDecorator.IsGlassSurface"/>），
/// 把「页场」与「父/整窗控件树」变成可声明、可对账的两种来源，而不是二选一写死。
/// </para>
/// <para>
/// <b>内容态</b>：背板属于低频背景还是可折射内容，由 <see cref="SurfaceBackdropContentClassifier"/> 单点给出——
/// 证据取的是**同一张背板位图**上的采样差分与相邻采样对的细节占比；控件树路径额外把落笔/失败计数写进帧 Detail。
/// 细节充足 ⇒ <see cref="SurfaceTextureFrame.ContentState"/> 为 <c>Present</c>（保留折射/色散）；
/// 结构不足 ⇒ <c>LowFrequency</c>（只保留 blur）；零差分 ⇒ <c>Flat</c>。
/// 页场缺失/尺寸不符 ⇒ 显式 <see cref="SurfaceTextureFrame.Unavailable"/>（带 <c>pagefield=</c> 事实），
/// 不伪造像素、不拿页底色冒充页场；控件树来源在页场缺失时仍可用不透明页色 + 控件树重建。
/// </para>
/// <para>
/// <b>生命周期</b>：<see cref="SurfaceTextureFrame.Content"/> 是**本类持有的副本**（页场位图属于帧快照，
/// 会随代次回收）；替换新帧时旧帧进入退休队列保留 <see cref="CapturePassPolicy"/> 声明的代数再释放，
/// 避免后台合成线程读到已释放位图。
/// </para>
/// <para>
/// <b>开销</b>：只在 (客户区尺寸, DPI, 屏幕原点, 内容版本, 页场引用, 来源) 任一变化时重建；
/// 页场路径 = 一次整窗拷贝 + 一次跨步差分抽样；控件树路径额外对非玻璃控件做一次 <c>WM_PRINT</c> 遍历。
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

    /// <summary>
    /// 本 producer 能真实产出的来源集合（**唯一能力事实**）：规则层与适配层都读它，
    /// 不再各自维护「引擎纹理/桌面不支持」的白名单。
    /// </summary>
    internal static readonly IReadOnlySet<SurfaceBackdropKind> ProducibleSources =
        new HashSet<SurfaceBackdropKind>
        {
            SurfaceBackdropKind.PageField,
            SurfaceBackdropKind.ParentComposite,
            SurfaceBackdropKind.WindowComposite,
        };

    private static readonly ConditionalWeakTable<Form, CaptureState> States = new();

    /// <summary>页场像素签名（弱键）：页场位图每拍新建，签名让缓存身份不再依赖引用。</summary>
    private static readonly ConditionalWeakTable<Bitmap, SignatureBox> PageFieldSignatures = new();

    /// <summary>帧版本序列（单一来源；只服务缓存键与引擎帧 token）。</summary>
    private static long _version;

    /// <summary>页场差分采样的目标点数（跨步取整后不超过它）。</summary>
    private const int SampleBudget = 4096;

    /// <summary>颜色差阈值（B+G+R 绝对差之和；与页底色比较，用于证明页场层真的落成像素）。</summary>
    private const int ColorDelta = 6;

    /// <summary>
    /// 当前线程是否处于控件树采集（真重入闸）。
    /// <para>采集通过 WM_PRINT 驱动控件自绘，而控件自绘会回调上屏段；若上屏段在此时落笔，
    /// 就会把「正在被采集的画面」写回窗体，形成递归与自反馈。此闸按线程记录**实际采集区间**，
    /// 不再恒为 false 的历史占位。</para>
    /// </summary>
    internal static bool IsCapturing => _capturing;

    [ThreadStatic] private static bool _capturing;

    /// <summary>采集一帧背板（UI 线程；变化驱动，无切片）。缺省来源 = 整窗合成（含非玻璃控件树）。</summary>
    /// <param name="form">窗口根。</param>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form)
        => Drive(form, SurfaceBackdropKind.WindowComposite);

    /// <summary>按声明来源采集一帧背板（页场 / 父面板合成 / 整窗合成）。</summary>
    /// <param name="form">窗口根。</param>
    /// <param name="source">声明来源。</param>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form, SurfaceBackdropKind source)
        => Drive(form, source);

    /// <summary>背板驱动的观测包装（声明来源）：只加计时/字节，不改缓存键与重建分支。</summary>
    private static SurfaceTextureFrame Drive(Form form, SurfaceBackdropKind source)
    {
        if (!SurfaceFrameStageAccount.Enabled) return DriveCore(form, source, out _, out _);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var frame = DriveCore(form, source, out var copyBytes, out var allocBytes);
        var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                        / System.Diagnostics.Stopwatch.Frequency;
        SurfaceFrameStageAccount.RecordBackdrop(SurfaceAmbient.IdOf(form), elapsedMs, copyBytes, allocBytes);
        return frame;
    }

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
                state.Content.PageFieldSignature = 0L;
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
    /// <param name="source">声明来源（页场 / 父面板合成 / 整窗合成）。</param>
    /// <param name="copyBytes">本拍重建时发生的整窗拷贝字节（缓存命中/失败早退 ⇒ 0）。</param>
    /// <param name="allocBytes">本拍新建整窗位图的分配字节（缓存命中/失败早退 ⇒ 0）。</param>
    private static SurfaceTextureFrame DriveCore(
        Form form, SurfaceBackdropKind source, out long copyBytes, out long allocBytes)
    {
        copyBytes = 0;
        allocBytes = 0;
        if (form is null || form.IsDisposed || !form.IsHandleCreated)
        {
            return BuildUnavailable(SurfaceCaptureReason.NotReady);
        }

        var treeSource = IsTreeSource(source);
        if (!ProducibleSources.Contains(source))
        {
            // 不可产来源必须显式失败：静默降为页场会让「引擎纹理/桌面」被冒充成「页场」，
            // 调用方无法从单一位置得知真实可用来源（来源选择策略分裂的第二种形态）。
            return new SurfaceTextureFrame(
                SurfaceTextureKind.None,
                new SurfaceLightCoverage(0f, 0f, 1f, 1f),
                96,
                0f,
                0f,
                0L,
                null,
                string.Empty,
                "backdrop-source-unsupported",
                "source=" + SurfaceBackdropFieldRules.TokenOf(source));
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
        // 版本四元组：页场签名 / 内容版本 / 几何（尺寸+DPI+原点）/ 来源。
        // 页场位图每拍新建 ⇒ 引用比较必 miss；签名只随像素变化，静态界面因此可以命中。
        var pageFieldSignature = pageField is null ? 0L : SignatureOf(pageField);

        lock (state.Sync)
        {
            var slot = state.Content;
            var geometrySame = slotGeometryMatches(slot, size, dpi, origin, source);
            if (slot.At != 0
                && slot.PageFieldSignature == pageFieldSignature
                && slot.ContentVersionAt == contentVersion
                && geometrySame)
            {
                return slot.Frame ?? slot.Failure ?? SurfaceTextureFrame.Unavailable;
            }

            // 采集间隔是重建判据（帧内核单源）：几何/来源未变时，页场像素变化最多每 IntervalMs 采一次。
            // 显式内容版本（NotifyContentChanged）不受节流：主题/内容切换必须立刻可见。
            if (slot.At != 0
                && geometrySame
                && slot.ContentVersionAt == contentVersion
                && Policy.IntervalMs > 0
                && now - slot.At < Policy.IntervalMs
                && slot.Frame is not null)
            {
                return slot.Frame;
            }
        }

        if (pageField is null && !treeSource)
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
            return StoreFailure(state, size, dpi, origin, contentVersion, now, 0L, Build(missing), source);
        }

        Bitmap? bitmap = null;
        var treeResult = default(ControlTreeResult);
        // 真重入闸：仅控件树来源会经 WM_PRINT 回调控件自绘；闸的开/关必须覆盖整个采集区间。
        var previousCapturing = _capturing;
        if (treeSource) _capturing = true;
        try
        {
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            allocBytes = 4L * size.Width * size.Height;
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
                if (pageField is not null)
                {
                    graphics.DrawImageUnscaled(pageField, 0, 0);
                }

                // 控件树来源：按声明只采非玻璃控件（玻璃面及其子树是本层自身/前景，采进来会双写）。
                if (treeSource)
                {
                    treeResult = PaintControlTree(graphics, form, source, size);
                }
            }

            var stride = StrideOf(size.Width, size.Height);
            var evidence = SampleBackdrop(bitmap, form.BackColor, stride);
            var samples = SampleCount(size.Width, size.Height, stride);
            // 页底写 + 页场读 + 采样读：三笔整窗量级，按 W×H 计；控件树另计临时位图与落笔。
            copyBytes = 12L * size.Width * size.Height + treeResult.CopyBytes;

            // 判定与内容态同源：同一张表给出「能不能交付」与「该摘哪些光学项」。
            var verdict = SurfaceBackdropContentClassifier.Classify(evidence);

            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Token(verdict.Verdict, verdict.Reason),
                treeResult.Painted, treeResult.Excluded, 0, 0, 0, treeResult.Failed,
                treeResult.FirstFailure ?? string.Empty, samples, 0, treeSource ? 1 : 0)
            {
                PageField = pageFieldState,
                PageDiffering = evidence.Differing,
            };

            if (!SurfaceBackdropCodes.IsSuccess(verdict.Verdict))
            {
                bitmap.Dispose();
                bitmap = null;
                return StoreFailure(state, size, dpi, origin, contentVersion, now, pageFieldSignature,
                    Build(facts) with { ContentState = verdict.Content }, source);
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
                facts.Format() + ";source=" + SurfaceBackdropFieldRules.TokenOf(source))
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
                slot.Source = source;
                slot.PageFieldSignature = pageFieldSignature;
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
            return StoreFailure(state, size, dpi, origin, contentVersion, now, 0L, Build(facts), source);
        }
        finally
        {
            _capturing = previousCapturing;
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
        long pageFieldSignature, SurfaceTextureFrame failure,
        SurfaceBackdropKind source = SurfaceBackdropKind.PageField)
    {
        failure = failure with
        {
            Detail = failure.Detail + ";source=" + SurfaceBackdropFieldRules.TokenOf(source),
        };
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
            // 失败不覆盖上一张成功帧：只有「本来就没有可用帧」时才把来源写进缓存身份，
            // 避免把旧帧的来源错记成新声明（有旧帧时让它按来源不匹配自然重建）。
            if (slot.Frame is null)
            {
                slot.Source = source;
            }

            slot.PageFieldSignature = pageFieldSignature;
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

    /// <summary>是否是控件树来源（父面板合成 / 整窗合成）。</summary>
    private static bool IsTreeSource(SurfaceBackdropKind source)
        => source is SurfaceBackdropKind.ParentComposite or SurfaceBackdropKind.WindowComposite;

    /// <summary>
    /// 控件树落笔（声明来源唯一实现）：按 z 序从底到顶逐控件 <c>WM_PRINT</c>。
    /// <para>边界：玻璃面及其子树被排除——它们属于本层自身/前景，采进来会让同一像素有两个写者。
    /// 非玻璃控件（文字/色块/面板底/输入框）进入背板，这是「父面板与控件树下采样」的兑现点。</para>
    /// </summary>
    /// <param name="canvas">整窗背板画布（已在页底/页场之上）。</param>
    /// <param name="form">窗口根。</param>
    /// <param name="source">声明来源。</param>
    /// <param name="canvasSize">画布像素尺寸。</param>
    private static ControlTreeResult PaintControlTree(
        Graphics canvas, Form form, SurfaceBackdropKind source, Size canvasSize)
    {
        var result = default(ControlTreeResult);
        Point formOrigin;
        try
        {
            formOrigin = form.PointToScreen(Point.Empty);
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.FirstFailure = ex.GetType().Name;
            return result;
        }

        if (source == SurfaceBackdropKind.WindowComposite)
        {
            for (var i = form.Controls.Count - 1; i >= 0; i--)
            {
                PaintControl(form.Controls[i], canvas, formOrigin, canvasSize, 0, excludeGlass: true, ref result);
            }

            return result;
        }

        // 父面板合成：取面积最大的可见顶层容器作为父面（页面面板），其子树即「控件树」。
        Control? parent = null;
        long bestArea = -1;
        for (var i = 0; i < form.Controls.Count; i++)
        {
            var child = form.Controls[i];
            if (!child.Visible || child.Width <= 0 || child.Height <= 0)
            {
                continue;
            }

            var area = (long)child.Width * child.Height;
            if (area > bestArea)
            {
                bestArea = area;
                parent = child;
            }
        }

        if (parent is not null)
        {
            // 父面板通常不是玻璃面，允许自身落笔；但若它就是玻璃面，必须按玻璃面排除，
            // 否则会把玻璃自身画进它自己的背板（自采样 → 递归重影）。
            PaintControl(parent, canvas, formOrigin, canvasSize, 0,
                excludeGlass: SkinDecorator.IsGlassSurface(parent), ref result);
        }

        return result;
    }

    /// <summary>单个控件及其子树落笔；失败只记事实，不让一次 <c>WM_PRINT</c> 失败拖垮整帧。</summary>
    private static void PaintControl(
        Control control, Graphics canvas, Point formOrigin, Size canvasSize, int depth,
        bool excludeGlass, ref ControlTreeResult result)
    {
        if (depth > 64)
        {
            result.Failed++;
            result.FirstFailure ??= "DepthLimit";
            return;
        }

        if (control is null || control.IsDisposed || !control.Visible
            || control.Width <= 0 || control.Height <= 0)
        {
            return;
        }

        if (excludeGlass && SkinDecorator.IsGlassSurface(control))
        {
            // 玻璃面自身 + 子树都不是「下层像素」：不采，避免双写与重影。
            result.Excluded++;
            return;
        }

        Rectangle rect;
        try
        {
            var screen = control.PointToScreen(Point.Empty);
            rect = new Rectangle(
                screen.X - formOrigin.X, screen.Y - formOrigin.Y, control.Width, control.Height);
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.FirstFailure ??= ex.GetType().Name;
            return;
        }

        if (!rect.IntersectsWith(new Rectangle(0, 0, canvasSize.Width, canvasSize.Height)))
        {
            return;
        }

        try
        {
            _ = control.Handle;
            using var snip = new Bitmap(control.Width, control.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(snip))
            {
                var hdc = graphics.GetHdc();
                try
                {
                    // 只画自身客户区；子控件由下面的递归按 z 序落笔（避免 WM_PRINT 一次把子树画两遍）。
                    SendMessage(control.Handle, WmPrint, hdc, (IntPtr)(PrfClient | PrfEraseBackground));
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }

            canvas.DrawImageUnscaled(snip, rect.X, rect.Y);
            result.Painted++;
            result.CopyBytes += 8L * control.Width * control.Height;
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.FirstFailure ??= ex.GetType().Name;
        }

        for (var i = control.Controls.Count - 1; i >= 0; i--)
        {
            PaintControl(control.Controls[i], canvas, formOrigin, canvasSize, depth + 1, true, ref result);
        }
    }

    private const int WmPrint = 0x0317;
    private const int PrfClient = 0x00000004;
    private const int PrfEraseBackground = 0x00000008;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>控件树落笔事实（进 <see cref="SurfaceBackdropFacts"/> 的 controls/excluded/failed）。</summary>
    private struct ControlTreeResult
    {
        internal int Painted;
        internal int Excluded;
        internal int Failed;
        internal string? FirstFailure;
        internal long CopyBytes;
    }

    private sealed class SignatureBox
    {
        internal long Value;
    }

    /// <summary>页场像素签名（64 位 FNV-1a；稀疏采样，避免整窗逐像素读取）。</summary>
    private static long SignatureOf(Bitmap bitmap)
    {
        var box = PageFieldSignatures.GetValue(bitmap, static _ => new SignatureBox());
        var value = Volatile.Read(ref box.Value);
        if (value != 0L)
        {
            return value;
        }

        value = ComputeSignature(bitmap) | 1L;
        Volatile.Write(ref box.Value, value);
        return value;
    }

    private static long ComputeSignature(Bitmap bitmap)
    {
        const int TargetSamples = 1024;
        var width = bitmap.Width;
        var height = bitmap.Height;
        if (width <= 0 || height <= 0)
        {
            return 0L;
        }

        var step = Math.Max(1, (int)Math.Sqrt((double)width * height / TargetSamples));
        var rect = new Rectangle(0, 0, width, height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var hash = 1469598103934665603UL;
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y += step)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (var x = 0; x < width; x += step)
                {
                    var i = x * 4;
                    hash = (hash ^ row[i]) * 1099511628211UL;
                    hash = (hash ^ row[i + 1]) * 1099511628211UL;
                    hash = (hash ^ row[i + 2]) * 1099511628211UL;
                    hash = (hash ^ row[i + 3]) * 1099511628211UL;
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return unchecked((long)hash);
    }

    /// <summary>几何 + 来源是否与缓存槽一致（几何变化必须立即重建，不受采集间隔节流）。</summary>
    private static bool slotGeometryMatches(
        FrameSlot slot, Size size, int dpi, Point origin, SurfaceBackdropKind source)
    {
        return slot.Width == size.Width
            && slot.Height == size.Height
            && slot.Dpi == dpi
            && slot.ScreenOriginPx == origin
            && slot.Source == source;
    }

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

        /// <summary>
        /// 本帧所依赖的页场像素签名（64 位内容指纹）。
        /// <para>页场位图每拍新建，引用比较必 miss；签名只随像素变化，静态页场可稳定命中。</para>
        /// </summary>
        internal long PageFieldSignature;

        /// <summary>本帧的声明来源（页场 / 父面板合成 / 整窗合成；来源变 ⇒ 必须重建）。</summary>
        internal SurfaceBackdropKind Source;

        /// <summary>本帧的位图版本号（<see cref="SurfaceTextureFrame.Version"/> 的留存副本，供 Info 上报）。</summary>
        internal long Version;
        internal long At;
    }
}



