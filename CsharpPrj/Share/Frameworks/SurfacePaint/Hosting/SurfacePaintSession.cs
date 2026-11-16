#nullable enable

using System;
using System.Drawing;
using System.Linq;
using Share.Conversation.Rendering.Surface;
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
/// 单宿主绘制会话（**载体无关的贴图入口**）：只消费窗口帧快照中的卡片完整面。
/// <para>2026-11-09 B4：合成收敛到 <see cref="SurfaceFrameComposer"/>；本类不再解析材质/采样光/请求引擎/建底图缓存。</para>
/// <para>快照缺失 ⇒ 不画像素并显式记账（禁静默回落第二套绘制路径）。</para>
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
    /// legacy 页底分支（`ComposedPresent=false` 时按控件切片重贴页场）的命中次数。
    /// <para>这是 D8 的**运行期**判据载体：composed 生效后该值必须停止增长（只降不升）。
    /// 静态删掉该分支会连降级路一起删（composed 失败时黑屏），故分歧只在运行时判。</para>
    /// </summary>
    public static long LegacyPageFieldHitCount => System.Threading.Interlocked.Read(ref _legacyPageFieldHits);

    /// <summary>构造会话。</summary>
    /// <param name="hostId">宿主标识（与快照卡片键同源）。</param>
    /// <param name="host">宿主端口。</param>
    /// <param name="backdrop">保留参数（快照已含背景，本类不再采集）。</param>
    /// <param name="light">保留参数（快照已含光态，本类不再采样）。</param>
    /// <param name="engine">保留参数（引擎帧由 Composer 产出）。</param>
    /// <param name="log">事件日志端口（可空 ⇒ 静默）。</param>
    public SurfacePaintSession(
        string hostId,
        ISurfaceHost host,
        ISurfaceBackdropSource? backdrop = null,
        ISurfaceLightSource? light = null,
        ISurfaceEnginePort? engine = null,
        ISurfaceEventLog? log = null)
    {
        _ = backdrop;
        _ = light;
        _ = engine;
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
    /// <param name="snapshot">窗口帧快照（null/无本卡 ⇒ 不画并记账）。</param>
    public SurfaceFrameResult Paint(Graphics graphics, Rectangle bounds, SurfaceFrameSnapshot? snapshot)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return new SurfaceFrameResult(_frame, SurfacePaintReport.Empty, false);

        // 像素归属守卫（INV-1）：本会话只允许 Composer 写像素；其余归属交属性投影/平台，禁双重写入。
        if (_renderOwner != SurfaceRenderOwner.Composer)
        {
            var code = "render-owner-" + _renderOwner.ToString().ToLowerInvariant();
            LastFailure = FailureOutcome.SkipUnit(code, _hostId, "not-pixel-owner");
            _frame++;
            _lastReport = new SurfacePaintReport(0, 0, 0, 0, 0, Detail(code));
            return new SurfaceFrameResult(_frame, _lastReport, false);
        }

        var viewport = _host.Viewport;

        // 页场是窗口级唯一产物：由整窗合成落一次。只有「本进程不申请整窗合成」时，
        // 兼容路径才按控件切片重贴（legacy 回退）；否则重复贴片会盖掉父卡边界与装饰环。
        // 申请值只读唯一计划（UiRenderPlanRuntime）；SurfaceCompositionOptions 是它的投影。
        if (!SurfaceCompositionOptions.Default.ComposedPresent && snapshot?.PageField is { } pageField)
        {
            var source = new Rectangle(viewport.OffsetX, viewport.OffsetY, bounds.Width, bounds.Height);
            if (source.Width > 0 && source.Height > 0
                && source.X >= 0 && source.Y >= 0
                && source.Right <= pageField.Width && source.Bottom <= pageField.Height)
            {
                // 运行期计数（D8）：该分支是否还在被走到，只能在这里记，不能用静态命中判断。
                System.Threading.Interlocked.Increment(ref _legacyPageFieldHits);
                graphics.DrawImage(pageField, bounds, source, GraphicsUnit.Pixel);
            }
        }

        if (snapshot is not null && snapshot.Cards.TryGetValue(_hostId, out var card))
        {
            if (card.Inherited)
            {
                _frame++;
                _lastReport = new SurfacePaintReport(0, 0, 0, 0, 0, Detail("snapshot-inherit"));
                LastFailure = null;
                _missingGeneration = long.MinValue;
                return new SurfaceFrameResult(_frame, _lastReport, false);
            }

            if (card.Face is not null)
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

        // E-4：静默按代次重置——同一代次只报一次；持续缺面必须随新帧持续可见（可降频）。
        var generation = snapshot?.Generation ?? 0;
        if (_missingGeneration != generation)
        {
            _missingGeneration = generation;
            _log.Write("surface.paint.snapshot-missing", new { host = _hostId, edge = _edgeMode.ToString() });
        }

        LastFailure = FailureOutcome.SkipUnit(
            "snapshot-missing", _hostId, snapshot is null ? "no-snapshot" : "face-missing");

        _frame++;
        _lastReport = new SurfacePaintReport(0, 0, 0, 0, 0, Detail("snapshot-face-missing"));
        return new SurfaceFrameResult(_frame, _lastReport, false);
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
