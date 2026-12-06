#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using Card.Contract.Plan;
using MathematicalAlgorithms.Lighting;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.FramePlan.Rasterizers.Gdi;
using Share.SurfacePaint.Geometry;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>一帧绘制结果（帧序号 + 结构化报告 + 是否命中缓存）。</summary>
/// <param name="Frame">帧序号（每帧推进一次，异常帧也推进）。</param>
/// <param name="Report">本帧报告。</param>
/// <param name="FromCache">是否命中缓存（贴图路径恒 false）。</param>
public readonly record struct SurfaceFrameResult(long Frame, SurfacePaintReport Report, bool FromCache)
{
    /// <summary>空帧。</summary>
    public static readonly SurfaceFrameResult Empty = new(0, SurfacePaintReport.Empty, false);
}

/// <summary>
/// 单宿主绘制会话（**载体无关的贴图入口**）：优先消费窗口帧快照中的卡片完整面。
/// <para>2026-11-09 B4：合成收敛到 <see cref="SurfaceFrameComposer"/>；本类不再解析材质/采样光/请求引擎/建底图缓存。</para>
/// <para>R6 落像素契约：快照缺面时不再「零像素静默返回」，而是按**声明材质 + 玻璃规格**在本控件画布上落一个可验证的模拟面
/// （页场切片 → 规格模糊 → 半透明染色 → 润边/主描边），同时保留 <c>snapshot-face-missing</c> 记账与补面请求。
/// 模拟面不是第二套玻璃实现：它只消费帧快照的页场/玻璃规格与已解析材质，不请求引擎、不采样背板、不改合成协议；
/// 模糊 σ 与光学量一律复用 Plate 的 <c>SurfaceGlassCompositionMath</c>，本类不持有第二份光学公式。</para>
/// </summary>
public sealed class SurfacePaintSession : IDisposable
{
    /// <summary>背板重建节流（毫秒；载体背板采集间隔引用本值）。</summary>
    public const int BackdropRefreshMs = 2000;

    private readonly string _hostId;
    private readonly ISurfaceHost _host;
    private readonly ISurfaceEventLog _log;
    private ResolvedMaterial? _material;
    private SurfaceEdgeMode _edgeMode = SurfaceEdgeMode.Material;
    private SurfaceRenderOwner _renderOwner = SurfaceRenderOwner.Composer;
    private long _frame;
    private SurfacePaintReport _lastReport = SurfacePaintReport.Empty;
    private long _missingGeneration = long.MinValue;
    private string? _presentationReason;

    /// <summary>本次 <see cref="Paint(Graphics,Rectangle,SurfaceFrameSnapshot?)"/> 内进入模拟面的累计耗时（算 paint 独占量用）。</summary>
    private double _emulatedFaceMsThisPaint;

    /// <summary>最近一次失败出口（U-4；成功帧 ⇒ null）。</summary>
    public FailureOutcome? LastFailure { get; private set; }

    /// <summary>
    /// 本会话累计「面比期望**大**」拒贴次数（= 控件缩小后旧面仍覆盖，内容会平移半个尺寸差）。
    /// <para>与 <see cref="StaleFaceSmallerCount"/> 分开计数：两者走同一条
    /// <c>snapshot-face-stale</c> 出口，不分开就分不清是哪种错位方向。计数是累计值（不随重置清零）。</para>
    /// </summary>
    public long StaleFaceLargerCount { get; private set; }

    /// <summary>本会话累计「面比期望**小**」拒贴次数（= 控件放大后旧面太窄，右/下会露底色）。</summary>
    public long StaleFaceSmallerCount { get; private set; }

    private static long _legacyPageFieldHits;

    /// <summary>
    /// 页场降级分支（快照页场缺席时按控件切片直接向环境场景取壁纸/渐变）的命中次数。
    /// <para>这是 D8 的**运行期**判据载体：composed 生效且页场在场后该值必须停止增长。
    /// 启动期/legacy 呈现模型没有快照页场，此分支是玻璃卡片背景透射的唯一像素来源。</para>
    /// </summary>
    public static long LegacyPageFieldHitCount => System.Threading.Interlocked.Read(ref _legacyPageFieldHits);

    /// <summary>构造会话。</summary>
    /// <param name="hostId">宿主标识（与快照卡片键同源）。</param>
    /// <param name="host">宿主端口。</param>
    /// <param name="log">事件日志端口（可空 ⇒ 静默）。</param>
    public SurfacePaintSession(
        string hostId,
        ISurfaceHost host,
        ISurfaceEventLog? log = null)
    {
        _hostId = string.IsNullOrEmpty(hostId) ? "surface-host" : hostId;
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log ?? NullSurfaceEventLog.Instance;
    }

    /// <summary>当前声明材质（诊断读取面；不参与绘制）。</summary>
    public ResolvedMaterial? Material => _material;

    /// <summary>当前材质指纹（诊断/缓存键片段；无材质 ⇒ null）。</summary>
    public string? MaterialKey => _material is null ? null : FingerprintOf(_material);

    /// <summary>最近一帧报告。</summary>
    public SurfacePaintReport LastReport => _lastReport;

    /// <summary>当前帧序号。</summary>
    public long Frame => _frame;

    /// <summary>材质指纹（含层参数摘要）。</summary>
    public static string FingerprintOf(ResolvedMaterial material)
        => SurfaceCacheKey.Fingerprint(material.MaterialId, material.FallbackUsed,
            SurfaceCacheKey.ParamDigest(material.Layers));

    /// <summary>挂载声明材质（只记账；绘制只读快照）。</summary>
    /// <param name="material">声明材质。</param>
    /// <param name="edgeMode">族声明边缘归属（诊断出口用）。</param>
    public void Attach(ResolvedMaterial? material, SurfaceEdgeMode edgeMode)
        => Attach(material, edgeMode, SurfaceRenderOwner.Composer);

    /// <summary>挂载声明材质并裁定像素归属（**签名只增不改**：旧两参签名保留为加法重载）。</summary>
    /// <param name="material">声明材质。</param>
    /// <param name="edgeMode">族声明边缘归属（诊断出口用）。</param>
    /// <param name="renderOwner">像素归属（attach 期裁定；INV-1 守卫的唯一输入）。</param>
    public void Attach(
        ResolvedMaterial? material, SurfaceEdgeMode edgeMode, SurfaceRenderOwner renderOwner)
    {
        _material = material;
        _edgeMode = edgeMode;
        _renderOwner = renderOwner;
    }

    /// <summary>兼容入口（B4 后为 no-op）：输入已固化在快照中。</summary>
    public IDisposable PinInputs(SurfaceRenderInputs inputs)
    {
        _ = inputs;
        return NoopScope.Instance;
    }

    /// <summary>兼容入口：返回当前光态（背景/视口不再由会话采集）。</summary>
    public SurfaceRenderInputs BuildRenderInputs(
        SurfaceViewport viewport, SurfaceLightState? light = null, bool forceBackdrop = false)
    {
        _ = viewport;
        _ = forceBackdrop;
        // 快照管线不再在会话内解析背景；光仍返回给探针/兼容调用方（不得静默丢光）。
        return SurfaceRenderInputs.Create(light, null, 0);
    }

    /// <summary>卸载。</summary>
    public void Release()
    {
        _material = null;
        _lastReport = SurfacePaintReport.Empty;
        _missingGeneration = long.MinValue;
        LastFailure = null;
    }

    /// <inheritdoc />
    public void Dispose() => Release();

    /// <summary>无快照兼容入口：显式走「快照缺失」路径（不画）。</summary>
    public SurfaceFrameResult Paint(Graphics graphics, Rectangle bounds)
        => Paint(graphics, bounds, snapshot: null);

    /// <summary>
    /// 在宿主画布上绘制一帧（**唯一贴图入口**）：只贴快照卡片面。
    /// </summary>
    /// <param name="graphics">宿主画布。</param>
    /// <param name="bounds">控件矩形（DIP 已换算为像素）。</param>
    /// <param name="snapshot">窗口帧快照（null/无本卡 ⇒ 仍按声明材质落模拟面并记账，不再零像素返回）。</param>
    public SurfaceFrameResult Paint(Graphics graphics, Rectangle bounds, SurfaceFrameSnapshot? snapshot)
    {
        if (!SurfaceFrameStageAccount.Enabled)
        {
            var direct = PaintCore(graphics, bounds, snapshot);
            RecordPresentation(snapshot, direct);
            return direct;
        }

        var windowId = snapshot?.WindowId;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _emulatedFaceMsThisPaint = 0d;
        try
        {
            var result = PaintCore(graphics, bounds, snapshot);
            RecordPresentation(snapshot, result);
            return result;
        }
        finally
        {
            var totalMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                          / System.Diagnostics.Stopwatch.Frequency;
            if (!string.IsNullOrEmpty(windowId))
            {
                SurfaceFrameStageAccount.RecordPaintControl(windowId, totalMs);
                // paint 是父阶段（含模拟面回退）；独占量 = 总耗时 − 本次进入模拟面的耗时，供阶段和对账。
                SurfaceFrameStageAccount.RecordPaintExclusive(
                    windowId, Math.Max(0d, totalMs - _emulatedFaceMsThisPaint));
            }
        }
    }

    private void RecordPresentation(SurfaceFrameSnapshot? snapshot, SurfaceFrameResult result)
    {
        if (snapshot?.Commit is not { } current || snapshot.CommitRecorder is not { } recorder) return;
        var code = _presentationReason ?? LastFailure?.Code ?? string.Empty;
        var state = result.Report.Ok > 0
            ? SurfaceFaceCommitState.Presented
            : code is "snapshot-inherit" or "snapshot-missing" or "paint-no-op"
                ? SurfaceFaceCommitState.Skipped
                : SurfaceFaceCommitState.Failed;
        var reason = code.Length > 0 ? code : null;
        var update = new SurfaceFaceTransportResult(_hostId, null, state, reason);
        snapshot.Commit = recorder(current, update);
    }

    private SurfaceFrameResult PaintCore(Graphics graphics, Rectangle bounds, SurfaceFrameSnapshot? snapshot)
    {
        _presentationReason = null;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            _presentationReason = "paint-no-op";
            return new SurfaceFrameResult(_frame, SurfacePaintReport.Empty, false);
        }

        // 像素归属守卫（INV-1）：本会话只允许 Composer 写像素；其余归属交属性投影/平台，禁双重写入。
        if (_renderOwner != SurfaceRenderOwner.Composer)
        {
            var code = "render-owner-" + _renderOwner.ToString().ToLowerInvariant();
            LastFailure = FailureOutcome.SkipUnit(code, _hostId, "not-pixel-owner");
            _frame++;
            _lastReport = new SurfacePaintReport(0, 0, 0, 0, 0, Detail(code));
            _presentationReason = code;
            return new SurfaceFrameResult(_frame, _lastReport, false);
        }

        var viewport = _host.Viewport;

        // 页场/卡片面优先消费整窗合成器快照；快照缺席时由模拟面直接向环境场景取切片
        // （legacy 也是像素生产者，否则壁纸永远铺不到玻璃卡下方）。
        SurfaceCardFace? card = null;
        if (snapshot is not null && snapshot.Cards.TryGetValue(_hostId, out var found)) card = found;
        if (card is not null)
        {
            // 帧存储淘汰旧代可能已释放面位图；已释放的 Face 不能参与尺寸/贴图判定。
            if (card.Face is not null && !SurfaceFaceVisibility.IsUsable(card.Face)) card = card with { Face = null };

            if (card.Inherited)
            {
                _frame++;
                _lastReport = new SurfacePaintReport(0, 0, 0, 0, 0, Detail("snapshot-inherit"));
                _presentationReason = "snapshot-inherit";
                LastFailure = null;
                _missingGeneration = long.MinValue;
                return new SurfaceFrameResult(_frame, _lastReport, false);
            }

            // 面已交付 ≠ 面有像素：玻璃面若全透明或与页场逐通道相同，按缺面处理，
            // 由下方模拟面出口落像素（否则「贴了一张等于页场的面」仍然是 0 差异）。
            var blankGlassFace = card.Face is not null
                && card.Glass
                && !SurfaceFaceVisibility.IsPresentable(card, snapshot?.PageField, viewport);

            if (card.Face is not null && !blankGlassFace)
            {
                // 贴图门（面尺寸闭包 + 尺寸匹配）：面是**上一拍几何**渲染的位图，控件 resize 后到新面到达之间
                // （一拍 tick + 合成耗时）面与控件矩形不再匹配——
                //   放大 ⇒ 面比控件窄：右/下露出下一层（页场/底色）、pad 亮带内移；
                //   缩小 ⇒ 面比控件大：内容整体平移半个尺寸差（Direction 相反的同一种错位）。
                // 盲贴（`pad = PadOfFace(...)` 后直接负偏移）两种都会静默掩盖。
                // 决策：**覆盖且尺寸匹配才贴**；否则拒绝贴旧面（露出底色但不错位）并请求补面。
                // 不采用「把 pad 算大一点」或「拉伸旧面填满」——那只是把尺寸差藏成错位/模糊。
                // 三种失败方向（缺右/下、面偏大、面偏小）共用下面这一条出口，不分支。
                // 计数按方向分开（面偏大 = 控件缩小；面偏小 = 控件放大），否则下次分不清是哪种错位。
                var expectedFace = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                    card.FaceBoundsDip, card.Bounds, bounds.Size, viewport.Scale);
                var fit = SurfaceFaceGeometry.FitOfFace(bounds, card.Face.Size, expectedFace);
                if (!fit.Matches)
                {
                    if (fit.SizeMatch == SurfaceFaceSizeMatch.Smaller) StaleFaceSmallerCount++;
                    else StaleFaceLargerCount++;

                    LastFailure = FailureOutcome.SkipUnit("snapshot-face-stale", _hostId, fit.Describe());
                    _frame++;
                    _lastReport = new SurfacePaintReport(0, 0, 0, 0, 0, Detail("snapshot-face-stale"));
                    _presentationReason = "snapshot-face-stale";
                    return new SurfaceFrameResult(_frame, _lastReport, false);
                }

                // 落笔位置同样只信契约（面在目标坐标系里的原点 = 目标原点 − pad）。
                graphics.DrawImageUnscaled(card.Face, fit.OuterPx.X, fit.OuterPx.Y);
                _frame++;
                _lastReport = new SurfacePaintReport(1, 1, 0, 0, 0, Detail("snapshot-face"));
                LastFailure = null;
                _missingGeneration = long.MinValue;
                return new SurfaceFrameResult(_frame, _lastReport, false);
            }
        }

        // R6 落像素契约：缺面时按声明材质落模拟面（页场透射 + 填充 alpha + 主描边）。
        // 仍保留 snapshot-face-missing 明细，保证补面请求与上游缺面统计不被模拟面掩盖。
        var emulated = TryPaintEmulatedFace(graphics, bounds, snapshot, card);

        // E-4：静默按代次重置——同一代次只报一次；持续缺面必须随新帧持续可见（可降频）。
        var generation = snapshot?.Generation ?? 0;
        if (_missingGeneration != generation)
        {
            _missingGeneration = generation;
            _log.Write("surface.paint.snapshot-missing", new { host = _hostId, edge = _edgeMode.ToString() });
            _log.Write("surface.paint.emulated-face", new
            {
                host = _hostId,
                tint = emulated.Tint,
                stroke = emulated.Stroke,
                backdrop = emulated.Backdrop,
                blur = emulated.Blur,
                rim = emulated.Rim,
                transmission = emulated.Transmission,
                contract = emulated.SatisfiesContract ? "met" : "gap",
                fill = emulated.FillArgb is { } fill ? fill.ToString("X8") : "-",
                material = _material?.MaterialId ?? "-",
            });
        }

        LastFailure = FailureOutcome.SkipUnit(
            "snapshot-missing", _hostId, snapshot is null ? "no-snapshot" : "face-missing");
        _presentationReason = "snapshot-missing";

        var details = emulated.Landed
            ? Detail("snapshot-face-missing").Merge(Detail("emulated-face"))
            : Detail("snapshot-face-missing");
        // Ok=1 表示「本拍确实落了可呈现像素」：载体双缓冲据此决定是否上屏；
        // snapshot-face-missing 仍在 Details 中，补面请求/缺面统计不受影响。
        _frame++;
        _lastReport = emulated.Landed
            ? new SurfacePaintReport(2, 1, 1, 0, 0, details)
            : new SurfacePaintReport(0, 0, 0, 0, 0, details);
        return new SurfaceFrameResult(_frame, _lastReport, false);
    }

    /// <summary>模拟面落笔证据。</summary>
    /// <param name="Tint">是否落了声明填充（叠色）。</param>
    /// <param name="Stroke">是否落了声明主描边。</param>
    /// <param name="Backdrop">是否落了页场切片（背景透射的来源）。</param>
    /// <param name="Blur">是否按规格对页场切片做了模糊（σ &gt; 0）。</param>
    /// <param name="Rim">是否落了菲涅尔润边（声明强度 &gt; 0 且该项生效）。</param>
    /// <param name="Transmission">背景透射是否非零：页场已落且填充 alpha 在 (0,255)。</param>
    /// <param name="FillArgb">选中填充的原始 ARGB（无填充 ⇒ null）。</param>
    private readonly record struct EmulatedFaceEvidence(
        bool Tint, bool Stroke, bool Backdrop, bool Blur, bool Rim, bool Transmission, int? FillArgb)
    {
        /// <summary>本拍是否真的落了像素。</summary>
        public bool Landed => Tint || Stroke || Backdrop;

        /// <summary>落像素契约：叠色 + 描边 + 非零背景透射。</summary>
        public bool SatisfiesContract => Tint && Stroke && Transmission;
    }

    /// <summary>
    /// 缺面时的模拟面：**载体事实 → 帧计划 → 同一 GDI 执行器**，不再自带第三套光学实现。
    /// <para>页场切片与「圆角外保持不透明」的基底仍属载体职责；模糊/染色/润边/描边一律由
    /// <see cref="SurfaceFramePlanRequestFactory.FromEmulatedFace"/> 装配成步骤、由
    /// <see cref="GdiFrameRasterizer"/> 落笔。σ 只经 <see cref="SurfaceBlurSigma.ResolveDip"/>
    /// 的<see cref="SurfaceBlurSigmaRead.Declaration"/>口径解析：规格因引擎无背板而摘除 Blur，不得传导到自备页场的回退面。</para>
    /// </summary>
    private EmulatedFaceEvidence TryPaintEmulatedFace(
        Graphics graphics, Rectangle bounds, SurfaceFrameSnapshot? snapshot, SurfaceCardFace? card)
    {
        if (!SurfaceFrameStageAccount.Enabled)
            return TryPaintEmulatedFaceCore(graphics, bounds, snapshot, card);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var evidence = TryPaintEmulatedFaceCore(graphics, bounds, snapshot, card);
        if (evidence.Landed)
        {
            var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                            / System.Diagnostics.Stopwatch.Frequency;
            _emulatedFaceMsThisPaint += elapsedMs;
            var pixels = 4L * Math.Max(0, bounds.Width) * Math.Max(0, bounds.Height);
            var windowId = snapshot?.WindowId;
            if (!string.IsNullOrEmpty(windowId))
            {
                SurfaceFrameStageAccount.RecordEmulatedFace(
                    windowId, elapsedMs, pixels * 2, evidence.Backdrop ? pixels : 0);
            }
        }

        return evidence;
    }

    private EmulatedFaceEvidence TryPaintEmulatedFaceCore(
        Graphics graphics, Rectangle bounds, SurfaceFrameSnapshot? snapshot, SurfaceCardFace? card)
    {
        if (_material is null) return default;
        // 只给玻璃/继承卡落模拟面：非玻璃的根页面（flat 实色）若也填，会把整窗壁纸挡死。
        // 卡尚未进入快照（首拍 card=null）时，用材质透明度作为判据：只有声明了透射填充的材质才允许落面。
        if (card is not null && !card.Glass && !card.Inherited) return default;

        var hasFill = UiMaterialFillPolicy.TrySelectFill(
            SurfaceMaterialFace.FillLayersOf(_material), out var selected);
        var fillAlpha = hasFill ? (int)((selected >> 24) & 0xFF) : 0;

        // 不透明填充没有「背景透射」可谈，且会把缺口盖成实色块：这类面交给页场/父面透出，不落模拟面。
        if (!hasFill || fillAlpha is 0 or 255) return default;

        var viewport = _host.Viewport;
        var scale = viewport.Scale > 0f ? viewport.Scale : 1f;

        // 页场来源：快照页场优先；缺席时向环境场景取同一切片（legacy 仍是像素生产者）。
        Bitmap? pageField = snapshot?.PageField;
        if (pageField is not null && !SurfaceFaceVisibility.IsUsable(pageField)) pageField = null;
        var ambientFallback = pageField is null && SurfaceAmbientScene.Enabled && viewport.IsValid;
        var sourceSlice = Rectangle.Empty;
        var destSlice = Rectangle.Empty;
        var backdrop = false;
        if (pageField is not null)
        {
            var source = new Rectangle(viewport.OffsetX, viewport.OffsetY, bounds.Width, bounds.Height);
            var clipped = Rectangle.Intersect(source, new Rectangle(0, 0, pageField.Width, pageField.Height));
            if (clipped.Width > 0 && clipped.Height > 0)
            {
                sourceSlice = clipped;
                destSlice = new Rectangle(
                    clipped.X - source.X, clipped.Y - source.Y, clipped.Width, clipped.Height);
                backdrop = true;
            }
        }
        else if (ambientFallback)
        {
            backdrop = true;
            System.Threading.Interlocked.Increment(ref _legacyPageFieldHits);
        }

        var boundsDip = new SurfaceDipRect(
            bounds.X / scale, bounds.Y / scale, bounds.Width / scale, bounds.Height / scale);
        var plan = SurfaceFramePlanner.Build(SurfaceFramePlanRequestFactory.FromEmulatedFace(
            _material, snapshot?.Facts?.Glass.Spec, boundsDip, boundsDip, backdrop, (int)selected));
        if (plan.Faces.Count == 0) return default;
        var face = plan.Faces[0];

        var tint = HasStep(face, SurfaceDrawOp.Fill);
        var stroke = HasStep(face, SurfaceDrawOp.Stroke);
        var hasBlurStep = HasStep(face, SurfaceDrawOp.Blur);
        var rim = HasInnerTint(face);
        var blur = false;

        if (backdrop)
        {
            // 页场切片先落到与面同尺寸的位图：既是模糊源，也是「圆角之外保持不透明」的基底。
            using var backdropSource = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            using (var sourceGraphics = Graphics.FromImage(backdropSource))
            {
                if (pageField is not null)
                {
                    sourceGraphics.DrawImage(pageField, destSlice, sourceSlice, GraphicsUnit.Pixel);
                }
                else
                {
                    SurfaceAmbientScene.PaintHostSurface(viewport, _hostId, sourceGraphics, log: _log);
                }
            }

            using var composed = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            using (var canvas = Graphics.FromImage(composed))
            {
                // 基底：圆角外/裁剪余量与窗口页场连续；光学步骤只落在圆角内沿。
                canvas.DrawImageUnscaled(backdropSource, 0, 0);
                var raster = new GdiFrameRasterizer().Rasterize(
                    new GdiFrameTarget(
                        canvas, new RectangleF(0f, 0f, bounds.Width, bounds.Height), backdropSource, scale),
                    face);
                blur = hasBlurStep && raster.PaintedSteps > 0;
            }

            // SourceCopy：目标像素 = 本卡面预合成的精确像素（含 alpha=255），不与载体再做一次混合。
            var previousMode = graphics.CompositingMode;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            try
            {
                graphics.DrawImageUnscaled(composed, bounds.X, bounds.Y);
            }
            finally
            {
                graphics.CompositingMode = previousMode;
            }
        }
        else
        {
            // 无页场：不伪造背景；计划已按「背板不可采样」把 Blur 降级/丢弃，这里只落填充/润边/描边。
            new GdiFrameRasterizer().Rasterize(
                new GdiFrameTarget(graphics, bounds, null, scale), face);
        }

        return new EmulatedFaceEvidence(
            tint, stroke, backdrop, blur, rim,
            Transmission: backdrop && tint && fillAlpha is > 0 and < 255,
            FillArgb: hasFill ? (int)selected : null);
    }

    private static bool HasStep(SurfaceFaceDrawPlan face, SurfaceDrawOp op)
    {
        for (var i = 0; i < face.Steps.Count; i++)
        {
            if (face.Steps[i].Op == op) return true;
        }

        return false;
    }

    private static bool HasInnerTint(SurfaceFaceDrawPlan face)
    {
        for (var i = 0; i < face.Steps.Count; i++)
        {
            var step = face.Steps[i];
            if (step.Op == SurfaceDrawOp.Tint
                && string.Equals(step.Params.Mode, "inner", StringComparison.Ordinal)) return true;
        }

        return false;
    }

    /// <summary>
    /// 单条明细报告（码 + 主体 = 宿主 id）。
    /// <para><c>snapshot-face-missing</c> 不在受控词表内 ⇒ 受控词落 <c>unspecified</c>、原文整段在 Detail；
    /// 因此缺面判定必须用 <see cref="SurfaceDegradationSet.ContainsCode"/> 精确判，不能用 <c>ContainsKind</c>。</para>
    /// </summary>
    private SurfaceDegradationSet Detail(string code)
        => SurfaceDegradationSet.FromLegacyLines(
            new[] { code }, SurfaceDegradationStage.Publish, SurfaceDegradationScope.Face, _hostId);

    private sealed class NoopScope : IDisposable
    {
        internal static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }
}
