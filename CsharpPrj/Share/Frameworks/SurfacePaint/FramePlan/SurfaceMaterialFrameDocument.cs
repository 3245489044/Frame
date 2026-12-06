#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Modules.CapabilityResolution;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace Share.SurfacePaint.FramePlan;

/// <summary>背板交付方式（由宿主事实与载体能力裁决，执行器不得再次猜测）。</summary>
public enum SurfaceBackdropDecision
{
    None = 0,
    Native = 1,
    Sampled = 2,
    Emulated = 3,
    Unavailable = 4,
}

/// <summary>逐面 alpha/backdrop/fallback 决策；两端执行器只消费该结论。</summary>
/// <param name="Alpha">属性/合成出口的 alpha 处理方式。</param>
/// <param name="Backdrop">背板交付方式。</param>
/// <param name="FallbackStep">本面实际生效的材质档位。</param>
/// <param name="Reason">决策原因（空串 = 无降级）。</param>
public sealed record SurfaceFrameProjectionDecision(
    UiAlphaHandling Alpha,
    SurfaceBackdropDecision Backdrop,
    SurfaceFallbackStep FallbackStep,
    string Reason = "")
{
    /// <summary>HTML 默认：保留 alpha，浏览器自行采样真实背板。</summary>
    public static readonly SurfaceFrameProjectionDecision HtmlDefault =
        new(UiAlphaHandling.Preserve, SurfaceBackdropDecision.Native, SurfaceFallbackStep.L0Full);

    /// <summary>GDI 默认：保留声明 alpha；有宿主快照时采样，否则按模拟背板处理。</summary>
    public static SurfaceFrameProjectionDecision Gdi(bool hasBackdrop, bool preserveAlpha, SurfaceFallbackStep fallback)
        => new(
            preserveAlpha ? UiAlphaHandling.Preserve : UiAlphaHandling.PrecompositeOpaque,
            hasBackdrop ? SurfaceBackdropDecision.Sampled : SurfaceBackdropDecision.Emulated,
            fallback,
            preserveAlpha ? string.Empty : ResolutionIssueCodes.PrecompositeOpaque);

    /// <summary>从解析期结论构造 GDI 决策；禁止执行器再按控件类型猜 alpha。</summary>
    public static SurfaceFrameProjectionDecision Gdi(ResolvedMaterial material, bool hasBackdrop)
    {
        ArgumentNullException.ThrowIfNull(material);
        var opaque = material.Reasons.Contains(
            ResolutionIssueCodes.PrecompositeOpaque, StringComparer.Ordinal);
        return Gdi(hasBackdrop, !opaque, material.FallbackStep);
    }
}

/// <summary>纹理/贴画的唯一方言无关绑定；CSS 与 GDI 都从这里取资源和九宫格事实。</summary>
public sealed record SurfaceTextureBinding(
    string LayerId,
    string Role,
    string AssetKey,
    string SliceText,
    string Repeat,
    string Anchor,
    string Size,
    bool IsDecal);

/// <summary>
/// 单材质的完整投影文档：帧步骤 + 边框模型 + 纹理 + 决策 + 材质修订。
/// 同一对象由 GDI/CSS 执行器共同消费，禁止任何一端再次解析材质层。
/// </summary>
public sealed record SurfaceMaterialFrameDocument(
    string MaterialId,
    string ClassMaterialId,
    string Slot,
    SurfaceDecoration Decoration,
    long MaterialRevision,
    string LayerHash,
    SurfaceFaceDrawPlan Face,
    BorderSpec Border,
    IReadOnlyList<ResolvedLayerSpec> Layers,
    float MaterialRadius,
    SurfaceGlassSpec? Glass,
    IReadOnlyList<SurfaceTextureBinding> Textures,
    IReadOnlyList<SurfaceIssue> Issues,
    SurfaceFrameProjectionDecision Decision)
{
    /// <summary>实际生效档位（回退材质优先）。</summary>
    public SurfaceFallbackStep FallbackStep => Decision.FallbackStep;

    /// <summary>alpha 结论。</summary>
    public UiAlphaHandling Alpha => Decision.Alpha;

    /// <summary>背板结论。</summary>
    public SurfaceBackdropDecision Backdrop => Decision.Backdrop;

    /// <summary>兼容旧调用：帧步骤列表。</summary>
    public IReadOnlyList<SurfaceDrawStep> Steps => Face.Steps;
}

/// <summary>文档集合的稳定指纹；只包含材质身份、目录修订与计划哈希。</summary>
public static class SurfaceFrameDocumentFingerprint
{
    /// <summary>计算有序文档集合指纹（不使用随机 string.GetHashCode）。</summary>
    public static string Of(IEnumerable<SurfaceMaterialFrameDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var builder = new System.Text.StringBuilder();
        foreach (var document in documents.OrderBy(document => document.Slot, StringComparer.Ordinal)
                     .ThenBy(document => document.MaterialId, StringComparer.Ordinal))
        {
            builder.Append(document.Slot).Append(':')
                .Append(document.MaterialId).Append(':')
                .Append(document.MaterialRevision).Append(':')
                .Append(document.LayerHash).Append(':')
                .Append((int)document.Decision.Alpha).Append(':')
                .Append((int)document.Decision.Backdrop).Append(':')
                .Append((int)document.Decision.FallbackStep).Append(':')
                .Append(document.Decision.Reason ?? string.Empty).Append(';');
        }

        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes);
    }
}

/// <summary>一帧的宿主包装；HostFrameId 由载体提供，不与另一载体的帧号比较。</summary>
public sealed record SurfaceFrameEnvelope(
    long HostFrameId,
    long Revision,
    string Fingerprint,
    IReadOnlyList<SurfaceMaterialFrameDocument> Faces);

/// <summary>统一提交结果。</summary>
public enum SurfaceFrameSubmissionResult
{
    Accepted = 0,
    Duplicate = 1,
    Stale = 2,
}

/// <summary>
/// 宿主单写者的帧顺序守卫：同一作用域内拒绝旧帧；同帧同修订同指纹幂等。
/// 宿主帧号只在本 carrier/view 作用域内有意义，禁止跨进程/跨载体比较。
/// </summary>
public sealed class SurfaceFrameSubmissionGuard
{
    private readonly object _gate = new();
    private long _hostFrameId = -1;
    private long _revision = -1;
    private string _fingerprint = string.Empty;
    private bool _hasAccepted;

    /// <summary>判定一帧是否可提交；Accepted 才推进水位，Stale/Duplicate 不改变状态。</summary>
    public SurfaceFrameSubmissionResult Decide(SurfaceFrameEnvelope frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            if (_hasAccepted && frame.HostFrameId < _hostFrameId)
                return SurfaceFrameSubmissionResult.Stale;

            if (_hasAccepted
                && frame.HostFrameId == _hostFrameId
                && frame.Revision == _revision
                && string.Equals(frame.Fingerprint, _fingerprint, StringComparison.Ordinal))
                return SurfaceFrameSubmissionResult.Duplicate;

            _hasAccepted = true;
            _hostFrameId = frame.HostFrameId;
            _revision = frame.Revision;
            _fingerprint = frame.Fingerprint ?? string.Empty;
            return SurfaceFrameSubmissionResult.Accepted;
        }
    }
}

/// <summary>请求与原始材质事实的同对象关联；不进入 BCL-only 的帧请求契约。</summary>
public static class SurfaceFrameRequestMaterialFacts
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        SurfaceFramePlanRequest, RequestFacts> Facts = new();

    /// <summary>写入卡片请求已经解析出的材质与玻璃事实。</summary>
    public static void Attach(
        SurfaceFramePlanRequest request, ResolvedMaterial? material, SurfaceGlassSpec? glass)
    {
        ArgumentNullException.ThrowIfNull(request);
        Facts.AddOrUpdate(request, new RequestFacts(material, glass));
    }

    /// <summary>读取关联事实；未关联（纯内核测试请求）返回 false。</summary>
    public static bool TryGet(
        SurfaceFramePlanRequest request, out ResolvedMaterial? material, out SurfaceGlassSpec? glass)
    {
        if (Facts.TryGetValue(request, out var facts))
        {
            material = facts.Material;
            glass = facts.Glass;
            return true;
        }

        material = null;
        glass = null;
        return false;
    }

    private sealed record RequestFacts(ResolvedMaterial? Material, SurfaceGlassSpec? Glass);
}

/// <summary>材质 → 完整帧文档的唯一计划入口。</summary>
public static class SurfaceMaterialFramePlanner
{
    /// <summary>一次解析材质并生成 FacePlan/Border/纹理绑定；调用方可缓存结果。</summary>
    public static SurfaceMaterialFrameDocument ForMaterial(
        ResolvedMaterial material,
        SurfaceOpCapability capability,
        SurfaceFrameProjectionDecision? decision = null,
        SurfaceGlassSpec? glass = null,
        long materialRevision = 0)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(capability);

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        // 材质级边框归一化必须看到完整层集（材质最大半径、多描边抑制与问题码）。
        // 这是唯一的 BorderSpec 全量入口；HTML/GDI 都消费结果，不再各自调用。
        var borderResult = BorderSpecProjection.Inspect(material);
        var border = borderResult.Spec;
        var request = SurfaceFramePlanRequestFactory.FromMaterial(material, specs, capability, glass);
        var plan = SurfaceFramePlanner.Build(request);
        var face = plan.Faces.Count > 0
            ? plan.Faces[0]
            : SurfaceFaceDrawPlan.None(material.Slot, material.MaterialId, SurfaceDipRect.Empty,
                SurfaceDipRect.Empty, plan.Issues.Count > 0 ? plan.Issues[0].Code : "plan-empty");
        return FromExecutedFace(material, specs, borderResult, plan, face, glass, decision, materialRevision);
    }

    /// <summary>仅用于没有托管绘制计划的引擎面；保留稳定身份，不伪造层、边框或几何。</summary>
    public static SurfaceMaterialFrameDocument IdentityOnly(
        string faceId, string materialId, string slot, string fingerprint)
        => new(materialId, materialId, slot, default, 0, fingerprint,
            SurfaceFaceDrawPlan.None(faceId, faceId, default, default, fingerprint),
            BorderSpec.Empty, Array.Empty<ResolvedLayerSpec>(), 0f, null,
            Array.Empty<SurfaceTextureBinding>(), Array.Empty<SurfaceIssue>(),
            SurfaceFrameProjectionDecision.Gdi(false, true, SurfaceFallbackStep.L0Full));

    /// <summary>从宿主已经构建/执行的 Face 创建文档；不得再次规划或替换几何。</summary>
    public static SurfaceMaterialFrameDocument FromExecutedFace(
        ResolvedMaterial material,
        ResolvedLayerSpecSet specs,
        BorderSpecProjectionResult borderResult,
        SurfaceFramePlan plan,
        SurfaceFaceDrawPlan face,
        SurfaceGlassSpec? glass,
        SurfaceFrameProjectionDecision? decision,
        long materialRevision)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentNullException.ThrowIfNull(borderResult);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(face);

        var effectiveDecision = decision ?? SurfaceFrameProjectionDecision.HtmlDefault;
        if (effectiveDecision.FallbackStep != material.FallbackStep)
            effectiveDecision = effectiveDecision with { FallbackStep = material.FallbackStep };

        var textures = new List<SurfaceTextureBinding>();
        for (var i = 0; i < specs.Specs.Count; i++)
        {
            var spec = specs.Specs[i];
            if (spec.Kind is not LayerPrimitive.Texture and not LayerPrimitive.Decal) continue;
            textures.Add(new SurfaceTextureBinding(
                spec.Role + "#" + i,
                spec.Role,
                spec.Asset,
                spec.SliceText,
                spec.Repeat,
                spec.Anchor,
                spec.Size,
                spec.Kind == LayerPrimitive.Decal));
        }

        var issues = new List<SurfaceIssue>(specs.Issues.Count + borderResult.Issues.Count + plan.Issues.Count);
        issues.AddRange(specs.Issues);
        issues.AddRange(borderResult.Issues);
        foreach (var issue in plan.Issues)
            issues.Add(new SurfaceIssue(issue.Code, issue.Detail));

        var layerHash = plan.Fingerprint;
        return new SurfaceMaterialFrameDocument(
            material.MaterialId,
            material.FallbackUsed ?? material.MaterialId,
            material.Slot,
            material.Decoration,
            materialRevision,
            layerHash,
            face,
            borderResult.Spec,
            specs.Specs,
            specs.MaterialRadius,
            glass,
            textures,
            issues,
            effectiveDecision);
    }
}
