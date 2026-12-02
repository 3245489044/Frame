#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MathematicalAlgorithms.Lighting;
using Modules.CapabilityResolution;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>图元名的唯一字面量（解析器内部跨文件共用，禁各写一份）。</summary>
internal static class SurfaceLayerPrimitives
{
    /// <summary>纯色实心面。</summary>
    public const string Fill = "fill";

    /// <summary>渐变实心面。</summary>
    public const string Gradient = "gradient";

    /// <summary>背板采样（真玻璃的唯一声明证据）。</summary>
    public const string Backdrop = "backdrop";
}

/// <summary>
/// 状态输入（**数据不是分支**）：生效状态 id + 该状态对声明令牌的覆盖。
/// <para>状态只覆盖「声明值」（令牌/材质选择），不改变层栈语义；状态 id 进修订键，使 hover/press 各自成面。</para>
/// </summary>
/// <param name="StateId">生效状态 id（空 = 默认态）。</param>
/// <param name="TokenOverrides">该状态的令牌覆盖（优先于档位令牌；null = 无覆盖）。</param>
public sealed record SurfaceStateInput(
    string StateId,
    IReadOnlyDictionary<string, string>? TokenOverrides = null);

/// <summary>
/// 解析选项（材质 × 状态 × 能力 × 预算 × DPI 中与「载体/窗口」相关的那部分输入）。
/// <para>全部可缺省：缺省值与迁移前行为一致（默认通道、默认预算、96 DPI、无状态、无最低档约束）。</para>
/// </summary>
public sealed record SurfaceMaterialResolveOptions
{
    /// <summary>写面通道（空 ⇒ <see cref="CapabilityMatrix.DefaultChannel"/>）。</summary>
    public string? Channel { get; init; }

    /// <summary>档位令牌表（token → 值）；未命中原样返回。</summary>
    public IReadOnlyDictionary<string, string>? Tokens { get; init; }

    /// <summary>帧预算（缺省 <see cref="SurfaceFrameBudget.Default"/>；σ 只在此处钳制）。</summary>
    public SurfaceFrameBudget? Budget { get; init; }

    /// <summary>栅格空间（缺省 96 DPI；DPI→像素只经此类换算）。</summary>
    public SurfaceRasterSpace? Raster { get; init; }

    /// <summary>状态输入（缺省 = 默认态）。</summary>
    public SurfaceStateInput? State { get; init; }

    /// <summary>族声明的最低档（null = 未声明，不做最低档裁决）。</summary>
    public SurfaceFallbackStep? MinimumStep { get; init; }

    /// <summary>族回落策略（只有 <see cref="SurfaceFallbackPolicy.RequireGlassFace"/> 才拉回最低档）。</summary>
    public SurfaceFallbackPolicy FallbackPolicy { get; init; } = SurfaceFallbackPolicy.AllowSolid;

    /// <summary>解析期兜底覆盖（Card 计划给出的回退优先于材质声明；空 = 读材质声明）。</summary>
    public string? FallbackOverride { get; init; }

    /// <summary>alpha 裁决覆盖（Card 写出口决策；null = 由能力矩阵按面能力裁决）。</summary>
    public UiAlphaHandling? AlphaOverride { get; init; }

    /// <summary>预合成不透明时记账用的原因码（由调用方从写出口策略传入）。</summary>
    public string AlphaOpaqueReason { get; init; } = UiAlphaRules.ReasonOpaqueOnly;

    /// <summary>是否要求玻璃面（<see cref="SurfaceFallbackPolicy.RequireGlassFace"/>）。</summary>
    public bool RequiresGlass => FallbackPolicy == SurfaceFallbackPolicy.RequireGlassFace;
}

/// <summary>
/// 材质解析器（**L2 唯一解析入口**）：材质 × 状态 × 能力 × 预算 × DPI → 统一解析结果。
/// <para>
/// 本类把原先散落在 <see cref="SurfaceResolver"/> / <see cref="LayeredResolver"/> /
/// <see cref="SurfaceFaceFallbackPolicy"/> 与各宿主里的判定收成一次纯函数调用：
/// 层栈裁剪（能力三态）、alpha 与面策略、回落梯度（L0–L5）、最低档拉回、
/// 有效 σ（声明值 → 预算钳制 → DPI 换算）与结构化原因码。
/// </para>
/// <para>不认识的输入一律可见降级（Issues + Reasons），禁静默落到某个默认材质。</para>
/// </summary>
public static class MaterialResolver
{
    /// <summary>解析一个槽的材质。</summary>
    /// <param name="program">表面程序（材质/层/资源声明）。</param>
    /// <param name="context">解析上下文（能力矩阵 / 层规格 / 资源问题）。</param>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="slot">语义槽。</param>
    /// <param name="materialId">材质 id（空 ⇒ 空材质结果）。</param>
    /// <param name="options">状态/预算/DPI/最低档等选项（null ⇒ 全部缺省）。</param>
    public static ResolvedMaterial Resolve(
        SurfaceProgramDeclaration program,
        SurfaceResolveContext context,
        string carrierId,
        string slot,
        string materialId,
        SurfaceMaterialResolveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(materialId);

        var resolve = options ?? new SurfaceMaterialResolveOptions();
        var carrier = carrierId ?? string.Empty;
        var channel = string.IsNullOrWhiteSpace(resolve.Channel)
            ? CapabilityMatrix.DefaultChannel
            : resolve.Channel!;
        var raster = resolve.Raster ?? SurfaceRasterSpace.Base96;
        var budget = resolve.Budget ?? SurfaceFrameBudget.Default;
        var stateId = resolve.State?.StateId ?? string.Empty;
        var resolveToken = TokenResolver(resolve.Tokens, resolve.State?.TokenOverrides);

        if (materialId.Length == 0)
        {
            return new ResolvedMaterial(slot, string.Empty, null, Array.Empty<ResolvedLayer>(), Array.Empty<SurfaceIssue>())
            {
                StateId = stateId,
                Dpi = raster.Dpi,
                Revision = RevisionOf(string.Empty, string.Empty, stateId, carrier, channel,
                    SurfaceFallbackStep.L0Full, 0f, raster.Dpi, null),
            };
        }

        if (!program.Materials.TryGetValue(materialId, out var material))
        {
            // 槽位已由材质级定位前缀承载（view:container:slot:materialId）⇒ Detail 只写材质 id，禁止再拼 slot。
            var missing = new SurfaceIssue("material-unknown", materialId);
            return new ResolvedMaterial(slot, materialId, null, Array.Empty<ResolvedLayer>(), new[] { missing })
            {
                StateId = stateId,
                Dpi = raster.Dpi,
                Reasons = new[] { "material-unknown:" + materialId },
                Revision = RevisionOf(materialId, materialId, stateId, carrier, channel,
                    SurfaceFallbackStep.L0Full, 0f, raster.Dpi, null),
            };
        }

        // C3：Card 计划给出的兜底优先（同一槽同一档只有一个兜底结论）；未给才读材质声明。
        var fallbackName = string.IsNullOrWhiteSpace(resolve.FallbackOverride)
            ? material.Fallback
            : resolve.FallbackOverride!;
        IReadOnlyDictionary<string, string>? fallbackRefs = null;
        if (!string.IsNullOrWhiteSpace(fallbackName)
            && program.Materials.TryGetValue(fallbackName, out var fallbackMaterial))
        {
            fallbackRefs = fallbackMaterial.Layers;
        }

        // 面能力协商（只喂事实）：实心面图元是否可用 / 能否承载 alpha、该通道能否承载 backdrop、材质是否声明 backdrop。
        var faceAvailable = false;
        var faceAcceptsAlpha = true;
        var declaresBackdrop = false;
        foreach (var layerName in ReferencedLayers(material, fallbackRefs))
        {
            if (!context.LayerSpecs.TryGetValue(layerName, out var layerSpec)) continue;
            if (string.Equals(layerSpec.Primitive, SurfaceLayerPrimitives.Backdrop, StringComparison.Ordinal))
            {
                declaresBackdrop = true;
                continue;
            }

            if (!IsSolidFacePrimitive(layerSpec.Primitive)) continue;
            var spec = context.Capabilities.SpecOf(carrier, channel, layerSpec.Primitive);
            if (!spec.Supported) continue;
            faceAvailable = true;
            if (!spec.Accepts(CapabilityStates.DomainAlpha)) faceAcceptsAlpha = false;
        }

        // alpha 的**唯一裁决点** = Card 写出口决策；缺省才由能力矩阵按面能力裁决（已登记降级口径）。
        var alphaKind = resolve.AlphaOverride ?? UiAlphaRules.Decide(faceAvailable, faceAcceptsAlpha);
        var alphaReason = resolve.AlphaOpaqueReason;

        // 完整层栈（Full）的语义是「任一层降级 ⇒ 整栈换 fallback 实色」；
        // 只有**原生精确**承载 backdrop 的通道才允许这套语义（emulated / supported-opaque 是近似通道）。
        var backdropSpec = context.Capabilities.SpecOf(carrier, channel, SurfaceLayerPrimitives.Backdrop);
        var provesBackdrop = backdropSpec.State == CapabilityState.Supported;
        var plan = SurfaceFaceFallbackPolicy.Negotiate(
            AlphaEntryOf(alphaKind),
            alphaReason,
            carrierCanBackdrop: provesBackdrop,
            declaresBackdrop);

        var domainClassifier = SurfaceFaceFallbackPolicy.Classifier(SurfaceColorDomain.Classify, plan);
        var resolution = plan.Strategy == SurfaceFaceStrategy.Graded
            ? LayeredResolver.ResolveGraded(
                context.LayerSpecs,
                material.Layers,
                context.Capabilities,
                carrier,
                resolveToken,
                fallbackName,
                fallbackRefs,
                channel,
                domainClassifier)
            : LayeredResolver.Resolve(
                context.LayerSpecs,
                material.Layers,
                context.Capabilities,
                carrier,
                resolveToken,
                fallbackName,
                fallbackRefs,
                channel,
                domainClassifier);

        var issues = new List<SurfaceIssue>(resolution.Issues.Count + 1);
        // 同因多报去重：载体未声明已在表面级报过一次，此处不逐层重复（内核保持「每层可见」，去重归口调用方）。
        var carrierDeclared = context.Capabilities.HasCarrier(carrier);
        foreach (var issue in resolution.Issues)
        {
            if (!carrierDeclared && string.Equals(issue.Code, ResolutionIssueCodes.CarrierUndeclared, StringComparison.Ordinal))
            {
                continue;
            }

            issues.Add(new SurfaceIssue(issue.Code, issue.Detail));
        }

        foreach (var layerName in ReferencedLayers(material, fallbackRefs))
        {
            if (context.AssetIssuesByLayer.TryGetValue(layerName, out var assetIssue))
            {
                issues.Add(new SurfaceIssue(assetIssue.Code, material.Name + ":" + layerName + ":" + assetIssue.Detail));
            }
        }

        // 装饰能力：取**实际生效材质**的显式声明（回退时按回退材质算，避免声明与层栈错位）。
        var decorSource = material;
        if (!string.IsNullOrEmpty(resolution.FallbackUsed)
            && program.Materials.TryGetValue(resolution.FallbackUsed, out var effectiveMaterial))
        {
            decorSource = effectiveMaterial;
        }

        var decoration = SurfaceDecorPlan.Parse(decorSource.Decor, out var unknownDecor);
        // 是否声明过由产物保真（decor="" 也算声明）；不能再按「非空」推断，否则静默缺声明永远合法。
        var decorDeclared = decorSource.DecorDeclared;
        foreach (var token in unknownDecor)
        {
            issues.Add(new SurfaceIssue("decor-unknown", decorSource.Name + ":" + token));
        }

        var effectiveLayers = new List<Modules.CapabilityResolution.ResolvedLayer>(resolution.Layers.Count);
        var layers = new List<ResolvedLayer>(resolution.Layers.Count);
        // 生效层栈来自哪张引用表（direct 或 fallback）：体积列必须与生效层栈同源，不能反读主材质。
        var effectiveRefs = resolution.FallbackUsed is null ? material.Layers : fallbackRefs ?? material.Layers;
        foreach (var layer in resolution.Layers)
        {
            // 全透明层（#RRGGBB00）在解析期剔除，不进入渲染栈：它本来就不可见，
            // 但 GDI+ 抗锯齿仍会在圆角边缘留下 1 通道级的合成残差。剔除后
            // 「某档把 token 置为全透明」= 该档像素与没有此层时逐像素一致（深档等价判据）。
            if (IsInvisible(layer)) continue;
            effectiveLayers.Add(layer);
            layers.Add(new ResolvedLayer(layer.Role, layer.Primitive, layer.Z, layer.Params)
            {
                // 体积列：声明缺列 ⇒ null（Unknown），显式 "0" ⇒ 0。两者不互相冒充（禁「缺省即 0」压平）。
                Depth = VolumeColumnOf(program, effectiveRefs, layer.Role, "depth", l => l.Depth, material.Name, issues),
                Thickness = VolumeColumnOf(program, effectiveRefs, layer.Role, "thickness", l => l.Thickness, material.Name, issues),
            });
        }

        // 等级裁决（单一入口）：实际层栈 + 降级事实 → 等级 + alpha 处理 + 原因码。
        var decision = SurfaceFaceFallbackPolicy.Decide(new SurfaceFaceFacts(
            plan,
            SurfaceFallbackStepPolicy.HasSolidFace(effectiveLayers),
            resolution.Degraded,
            resolution.FallbackUsed));

        // 回落梯度（单一入口）：原始档 + 最低档拉回一次给出。
        var judgment = FallbackLadder.Judge(decision.Step, resolve.MinimumStep, resolve.RequiresGlass);

        var reasons = BuildReasons(resolution, decision, judgment, declaresBackdrop, backdropSpec, alphaKind);

        // 有效 σ（DIP）：声明值 → 档位否决 → 预算钳制；像素值只经栅格空间换算。
        var sigmaDip = EffectiveSigmaDip(layers, decision.Step, budget, reasons);
        var sigmaPixels = sigmaDip > 0f ? raster.PxOf(sigmaDip) : 0f;

        var alphaOpaqueOnly = decision.Alpha == SurfaceAlphaHandling.PrecompositeOpaque;
        if (decision.Step != SurfaceFallbackStep.L0Full && decision.Reason.Length > 0)
        {
            issues.Add(new SurfaceIssue("face-degraded", material.Name + ":" + decision.Reason));
        }

        // 像素承载方式（身份 × alpha 的**唯一绑定**）：
        //   预合成不透明（属性通道）⇒ FlatOnly；回退到无 backdrop 声明的材质（如 flat）⇒ FlatOnly；
        //   其余按「本通道是否原生精确承载 backdrop」落 ProvedGlass / EmulatedGlass。
        var effectiveDeclaresBackdrop = DeclaresBackdropLayer(effectiveRefs, context.LayerSpecs);
        var glassIdentity = SurfaceGlassIdentityRules.ForPixels(
            effectiveDeclaresBackdrop,
            provedPixels: provesBackdrop,
            precompositeOpaque: alphaOpaqueOnly);

        return new ResolvedMaterial(slot, materialId, resolution.FallbackUsed, layers, issues)
            with
            {
                GlassIdentity = glassIdentity,
                FallbackStep = decision.Step,
                // 声明面原样带出（不是 FallbackUsed）：玻璃回退形态只认材质/计划写了什么。
                Fallback = fallbackName,
                Decoration = decoration,
                DecorDeclared = decorDeclared,
                // 相交行为与装饰同源（生效材质）：未声明 ⇒ null，显式 stack ⇒ Stack，禁把缺省写回。
                Overlap = OverlapOf(decorSource.Overlap, decorSource.Name, issues),
                // 板介质节点与装饰同源（生效材质）：声明键缺省 ⇒ 空串（显式缺失，不猜节点）。
                VoxelNode = VoxelNodeOf(program, resolution.FallbackUsed ?? materialId),
                StateId = stateId,
                EffectiveStep = judgment.EffectiveStep,
                BelowMinimum = judgment.BelowMinimum,
                EffectiveSigmaDip = sigmaDip,
                EffectiveSigmaPixels = sigmaPixels,
                Dpi = raster.Dpi,
                Reasons = reasons,
                Revision = RevisionOf(material.Name, resolution.FallbackUsed ?? materialId, stateId, carrier, channel,
                    judgment.EffectiveStep, sigmaDip, raster.Dpi, effectiveRefs),
            };
    }

    /// <summary>
    /// 结构化原因码（载体无关受控词）：能力剔除/模拟、材质回退、预合成、σ 钳制、背板不可用、越级降级。
    /// <para>顺序稳定（先能力事实、后裁决事实），去重保序；空 = 无降级。</para>
    /// </summary>
    private static List<string> BuildReasons(
        LayerResolution resolution,
        SurfaceFaceDecision decision,
        SurfaceFallbackJudgment judgment,
        bool declaresBackdrop,
        CapabilitySpec backdropSpec,
        UiAlphaHandling alpha)
    {
        var reasons = new List<string>(resolution.Issues.Count + 4);
        foreach (var issue in resolution.Issues)
        {
            switch (issue.Code)
            {
                case ResolutionIssueCodes.Unsupported:
                    Add(reasons, "unsupported:" + LastSegment(issue.Detail));
                    break;
                case ResolutionIssueCodes.Emulated:
                    Add(reasons, "emulated:" + LastSegment(issue.Detail));
                    break;
                case ResolutionIssueCodes.MaterialDegraded:
                    Add(reasons, "material-degraded:" + issue.Detail);
                    break;
                case ResolutionIssueCodes.ValueOutOfDomain:
                    Add(reasons, "value-out-of-domain:" + issue.Detail);
                    break;
                case ResolutionIssueCodes.CarrierUndeclared:
                case ResolutionIssueCodes.LayerUnknown:
                    Add(reasons, issue.Code + ":" + issue.Detail);
                    break;
            }
        }

        if (declaresBackdrop && !backdropSpec.Supported)
        {
            Add(reasons, ResolutionIssueCodes.BackdropUnavailable);
        }

        if (alpha == UiAlphaHandling.PrecompositeOpaque)
        {
            Add(reasons, ResolutionIssueCodes.PrecompositeOpaque);
        }

        // 无实心面 / 面不可表达：这两类 L5 不是「玻璃降级」，而是「根本画不出面」，单独给码便于宿主识别。
        if (string.Equals(decision.Reason, SurfaceFaceFallbackPolicy.ReasonNoSolidFace, StringComparison.Ordinal))
        {
            Add(reasons, SurfaceFaceFallbackPolicy.ReasonNoSolidFace);
        }
        else if (string.Equals(decision.Reason, SurfaceFaceFallbackPolicy.ReasonFaceUnsupported, StringComparison.Ordinal))
        {
            Add(reasons, SurfaceFaceFallbackPolicy.ReasonFaceUnsupported);
        }

        if (judgment.Reason.Length > 0)
        {
            Add(reasons, judgment.Reason);
        }

        return reasons;
    }

    /// <summary>
    /// 有效 σ（DIP）：只认声明层栈的 backdrop 层（blur 字面量 / thickness × per-depth，唯一入口
    /// <see cref="SurfaceBlurSigma.ResolveDip"/>）；档位非 L0（模糊已丢失）⇒ 0；超预算 ⇒ 钳到上限并记 <c>blur-clamped</c>。
    /// </summary>
    private static float EffectiveSigmaDip(
        IReadOnlyList<ResolvedLayer> layers,
        SurfaceFallbackStep step,
        SurfaceFrameBudget budget,
        List<string> reasons)
    {
        if (step != SurfaceFallbackStep.L0Full) return 0f;

        var specSet = ResolvedLayerSpecProjection.Parse(layers);
        var sigma = SurfaceBlurSigma.ResolveDip(null, specSet.Specs, SurfaceBlurSigmaRead.Declaration);
        if (sigma <= 0f) return 0f;

        if (budget.MaxBlurSigma > 0f && sigma > budget.MaxBlurSigma)
        {
            Add(reasons, ResolutionIssueCodes.BlurClamped);
            return budget.MaxBlurSigma;
        }

        return sigma;
    }

    /// <summary>令牌换值：状态覆盖优先于档位令牌；未命中 ⇒ 原样。</summary>
    private static Func<string, string> TokenResolver(
        IReadOnlyDictionary<string, string>? tokens,
        IReadOnlyDictionary<string, string>? stateTokens)
    {
        if (stateTokens is { Count: > 0 })
        {
            return value => stateTokens.TryGetValue(value, out var stateValue)
                ? stateValue
                : tokens is not null && tokens.TryGetValue(value, out var baseValue) ? baseValue : value;
        }

        return tokens is not null
            ? value => tokens.TryGetValue(value, out var resolved) ? resolved : value
            : static value => value;
    }

    /// <summary>实心面图元（材质能否承载 alpha 的判据面；与 <see cref="SurfaceFallbackStepPolicy.HasSolidFace"/> 同口径）。</summary>
    private static bool IsSolidFacePrimitive(string primitive)
        => string.Equals(primitive, SurfaceLayerPrimitives.Fill, StringComparison.Ordinal)
           || string.Equals(primitive, SurfaceLayerPrimitives.Gradient, StringComparison.Ordinal);

    /// <summary>层不可见 = 主色 alpha 为 00（只识别 <c>#RRGGBBAA</c> 的完全透明，其余原样保留）。</summary>
    private static bool IsInvisible(Modules.CapabilityResolution.ResolvedLayer layer)
        => layer.Params.TryGetValue("value", out var value)
           && value.Length == 9
           && value[0] == '#'
           && string.Equals(value.Substring(7, 2), "00", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> ReferencedLayers(
        SurfaceMaterialDeclaration material,
        IReadOnlyDictionary<string, string>? fallbackRefs)
    {
        foreach (var layerRef in material.Layers.Values) yield return layerRef;
        if (fallbackRefs is null) yield break;
        foreach (var layerRef in fallbackRefs.Values) yield return layerRef;
    }

    /// <summary>某引用表里是否含 backdrop 层（生效层栈的身份判据；回退到 <c>flat</c> 时为 false）。</summary>
    private static bool DeclaresBackdropLayer(
        IReadOnlyDictionary<string, string>? refs,
        IReadOnlyDictionary<string, LayerSpec> layerSpecs)
    {
        if (refs is null) return false;
        foreach (var layerName in refs.Values)
        {
            if (layerSpecs.TryGetValue(layerName, out var spec)
                && string.Equals(spec.Primitive, SurfaceLayerPrimitives.Backdrop, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 层体积列的唯一读取点（角色 → 生效引用表的层名 → 声明列原文 → 可空浮点）。
    /// <para>缺列 = <c>null</c>（Unknown），显式 <c>"0"</c> = <c>0</c>（NotApplicable）——两者是两个事实；
    /// 非法值产材质级 <c>&lt;column&gt;-invalid</c> 并同样返回 <c>null</c>（不静默取 0）。</para>
    /// </summary>
    private static float? VolumeColumnOf(
        SurfaceProgramDeclaration program,
        IReadOnlyDictionary<string, string> refs,
        string role,
        string column,
        Func<SurfaceLayerSpec, string> read,
        string materialName,
        List<SurfaceIssue> issues)
    {
        if (!refs.TryGetValue(role, out var layerName)) return null;
        if (!program.Layers.TryGetValue(layerName, out var layer)) return null;

        var raw = read(layer);
        if (raw.Length == 0) return null;
        if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && float.IsFinite(value))
        {
            return value;
        }

        issues.Add(new SurfaceIssue(column + "-invalid", materialName + ":" + layerName + "=" + raw));
        return null;
    }

    /// <summary>
    /// 相交行为列的唯一解析点（<c>stack</c> / <c>penetrate</c>）。
    /// <para>缺列 ⇒ <c>null</c>（Unknown，下游自选缺省）；未知词 ⇒ <c>overlap-unknown</c> 记账并同样返回 <c>null</c>。</para>
    /// </summary>
    private static SurfaceOverlap? OverlapOf(string raw, string materialName, List<SurfaceIssue> issues)
    {
        if (raw.Length == 0) return null;
        if (string.Equals(raw, "stack", StringComparison.Ordinal)) return SurfaceOverlap.Stack;
        if (string.Equals(raw, "penetrate", StringComparison.Ordinal)) return SurfaceOverlap.Penetrate;

        issues.Add(new SurfaceIssue("overlap-unknown", materialName + ":" + raw));
        return null;
    }

    /// <summary>板介质节点列的唯一读取点（<c>material_&lt;id&gt;_voxel_node</c>；缺键 ⇒ 空串，不猜节点）。</summary>
    private static string VoxelNodeOf(SurfaceProgramDeclaration program, string materialId)
        => program.Settings.TryGetValue("material_" + materialId + "_voxel_node", out var node)
            ? node.Trim()
            : string.Empty;

    /// <summary>Card alpha 词 → 内核承载枚举（唯一映射点；内核不引用 Card）。</summary>
    private static SurfaceAlphaHandling AlphaEntryOf(UiAlphaHandling alpha) => alpha switch
    {
        UiAlphaHandling.Preserve => SurfaceAlphaHandling.Preserve,
        UiAlphaHandling.PrecompositeOpaque => SurfaceAlphaHandling.PrecompositeOpaque,
        _ => SurfaceAlphaHandling.Unavailable,
    };

    /// <summary>定位串的最后一段（<c>role:layer:primitive</c> → <c>primitive</c>；无分隔符 ⇒ 原样）。</summary>
    private static string LastSegment(string detail)
    {
        var separator = detail.LastIndexOf(':');
        return separator >= 0 && separator + 1 < detail.Length ? detail[(separator + 1)..] : detail;
    }

    /// <summary>去重保序追加（原因码是集合，重复只保留首次出现的位置）。</summary>
    private static void Add(List<string> reasons, string reason)
    {
        if (reason.Length == 0) return;
        for (var i = 0; i < reasons.Count; i++)
        {
            if (string.Equals(reasons[i], reason, StringComparison.Ordinal)) return;
        }

        reasons.Add(reason);
    }

    /// <summary>
    /// 修订键（face/blur 缓存共用）：材质 × 状态 × 载体 × 通道 × 生效档 × σ × DPI × 生效层引用。
    /// <para>只含解析期已知事实；背板版本/光场帧等由下游在各自缓存键上追加，不在此伪造。</para>
    /// </summary>
    private static string RevisionOf(
        string materialId,
        string effectiveMaterialId,
        string stateId,
        string carrier,
        string channel,
        SurfaceFallbackStep step,
        float sigmaDip,
        int dpi,
        IReadOnlyDictionary<string, string>? refs)
    {
        var builder = new StringBuilder(96);
        builder.Append(materialId).Append('|').Append(effectiveMaterialId).Append('|')
            .Append(stateId).Append('|').Append(carrier).Append('|').Append(channel).Append('|')
            .Append((int)step).Append('|')
            .Append(sigmaDip.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(dpi);
        if (refs is not null)
        {
            foreach (var pair in refs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                builder.Append('|').Append(pair.Key).Append('=').Append(pair.Value);
            }
        }

        return Signature.Sha256(builder.ToString());
    }
}
