#nullable enable

using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Lighting;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint.FramePlan;

/// <summary>
/// 载体事实 → 帧计划输入（**唯一转换点**）：<c>SurfaceBackendRequest</c> 的载体值（RectangleF/材质层/玻璃）
/// 只在此处换成 <see cref="SurfaceFramePlanRequest"/> 的载体无关类型。
/// <para>F2 阶段只供影子账使用（不参与绘制）；计划本身不含任何 System.Drawing / CSS / 引擎类型。</para>
/// </summary>
public static class SurfaceFramePlanRequestFactory
{
    /// <summary>单卡请求 → 单面帧计划输入（载体能力由宿主合成事实协商）。</summary>
    /// <param name="request">本卡后端请求（Composer 已按槽裁决填好 Facts）。</param>
    /// <param name="composition">宿主合成能力（只用于能力协商）。</param>
    /// <param name="backdrop">本面背板事实（是否可采样 + 键；由载体按自己的真实来源给出）。</param>
    public static SurfaceFramePlanRequest FromCard(
        SurfaceBackendRequest request, SurfaceCompositionCapability composition,
        SurfaceBackdropPlanFact backdrop)
        => FromCard(request, CapabilityOf(composition), backdrop);

    /// <summary>单卡请求 → 单面帧计划输入（能力集由调用方给出）。</summary>
    /// <param name="request">本卡后端请求。</param>
    /// <param name="capability">算子能力集（载体能兑现的算子；唯一协商结果）。</param>
    /// <param name="backdrop">本面背板事实（来源有无与载体能力分离）。</param>
    public static SurfaceFramePlanRequest FromCard(
        SurfaceBackendRequest request, SurfaceOpCapability capability,
        SurfaceBackdropPlanFact backdrop)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(capability);

        var viewport = request.Viewport;
        var scale = viewport.Scale > 0f ? viewport.Scale : 1f;
        var clip = new SurfaceDipRect(0f, 0f, viewport.Width / scale, viewport.Height / scale);
        var binding = SurfaceSlotMaterials.Resolve(request.Plan, request.Decor.MaterialSlot, request.Materials);
        var material = binding.Material;
        var bounds = FaceBoundsDipOf(request.Card, material, viewport);
        var glass = GlassOf(request, capability, backdrop);
        var layers = LayersOf(
            material, request.Light, request.Facts?.Glass.Spec.Optics.BlurPerDepth, out var layerIssues);
        var radius = material is null
            ? 0f
            : ResolvedLayerSpecProjection.ParseCached(material.Layers).MaterialRadius;

        var face = material is null
            ? SurfaceFacePlanInput.Unavailable(
                request.Decor.MaterialSlot, request.Card.Key, bounds, clip,
                request.Decor.Depth, glass, "material-missing:" + binding.Code)
            : new SurfaceFacePlanInput(
                request.Decor.MaterialSlot, request.Card.Key, bounds, clip, radius,
                request.Decor.Depth, glass, layers, layerIssues);

        var resolution = request.Plan.FaceResolutions.Of(request.Decor.MaterialSlot);
        var view = resolution?.View ?? string.Empty;

        return new SurfaceFramePlanRequest(
            string.IsNullOrEmpty(request.Plan.Carrier) ? "winforms" : request.Plan.Carrier,
            view,
            new SurfaceDipSize(clip.Width, clip.Height),
            SurfacePageFieldPlanInput.Unavailable("page-field-outside-card-request"),
            new[] { face },
            capability);
    }

    /// <summary>
    /// 单个材质 → 单面计划请求（HTML 无几何：bounds/clip 为空，只用于材质层投影）。
    /// </summary>
    /// <param name="material">已解析材质。</param>
    /// <param name="capability">载体能力集（HTML = 支持背板与全部算子）。</param>
    public static SurfaceFramePlanRequest FromMaterial(
        ResolvedMaterial material, SurfaceOpCapability capability)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(capability);

        var layers = LayersOf(material, null, null, out var layerIssues);
        var radius = ResolvedLayerSpecProjection.ParseCached(material.Layers).MaterialRadius;
        var face = new SurfaceFacePlanInput(
            material.Slot, material.MaterialId, SurfaceDipRect.Empty, SurfaceDipRect.Empty,
            radius, 0, SurfaceGlassPlanInput.Opaque, layers, layerIssues);

        return new SurfaceFramePlanRequest(
            "html", string.Empty, SurfaceDipSize.Empty,
            SurfacePageFieldPlanInput.Unavailable("page-field-not-in-material-plan"),
            new[] { face }, capability);
    }

    /// <summary>宿主合成能力 → 算子能力集（唯一协商点；禁读材质名）。</summary>
    /// <param name="composition">宿主合成能力。</param>
    public static SurfaceOpCapability CapabilityOf(SurfaceCompositionCapability composition)
    {
        var supportsBackdrop = composition.SupportsDesktopBackdrop
            || composition.SupportsGpuComposition
            || composition.Mode == SurfaceCompositionMode.LayeredWindow;
        return SurfaceOpCapability.Of(supportsBackdrop, composition.SupportsOwnerDraw);
    }

    /// <summary>玻璃事实：档位 + 本面背板事实 + 光学项（均来自已解析事实）。</summary>
    private static SurfaceGlassPlanInput GlassOf(
        SurfaceBackendRequest request, SurfaceOpCapability capability, SurfaceBackdropPlanFact backdrop)
    {
        if (request.Facts?.Glass.Spec is not { } spec) return SurfaceGlassPlanInput.Opaque;

        var isGlass = spec.Tier != GlassTier.Unsupported;
        if (!isGlass) return SurfaceGlassPlanInput.Opaque;

        var optical = new List<SurfaceDrawOp>(2);
        for (var i = 0; i < capability.AvailableOps.Count; i++)
        {
            var op = capability.AvailableOps[i];
            if (op is SurfaceDrawOp.Blur or SurfaceDrawOp.Tint) optical.Add(op);
        }

        // 背板键只由「本面真的可采样」给出（与载体能力解耦）：能力说不支持背板时，
        // 计划阶段按 BackdropFallbacks 降级；能力说支持但本面无来源时同样按事实降级。
        return new SurfaceGlassPlanInput(true, backdrop, optical);
    }

    /// <summary>把「本面是否可采样」包成计划事实（唯一键拼写点）。</summary>
    /// <param name="request">本卡请求（取窗口 id）。</param>
    /// <param name="sampled">载体判定的采样结果。</param>
    public static SurfaceBackdropPlanFact BackdropFact(SurfaceBackendRequest request, bool sampled)
        => sampled ? SurfaceBackdropPlanFact.SampledWith("backdrop:" + request.WindowId) : SurfaceBackdropPlanFact.None;

    /// <summary>面矩形（DIP）：与 <see cref="SurfaceFaceGeometry.ComputePadPx"/> 同一正算（外扩 pad 按 DIP 记）。</summary>
    private static SurfaceDipRect FaceBoundsDipOf(
        SurfaceCardGeometry card, ResolvedMaterial? material, SurfaceViewport viewport)
    {
        var bounds = card.BoundsDip;
        var scale = viewport.Scale;
        if (scale <= 0f) return ToDip(bounds.X, bounds.Y, bounds.Width, bounds.Height);

        var padDip = SurfaceFaceGeometry.ComputePadPx(material, scale) / scale;
        if (padDip <= 0f) return ToDip(bounds.X, bounds.Y, bounds.Width, bounds.Height);

        return new SurfaceDipRect(
            bounds.X - padDip, bounds.Y - padDip, bounds.Width + padDip * 2, bounds.Height + padDip * 2);
    }

    private static SurfaceDipRect ToDip(float x, float y, float width, float height)
        => new(x, y, width, height);

    /// <summary>材质层 → 强类型层事实（解析结果复用缓存；未知图元记为层问题，禁静默丢）。</summary>
    private static IReadOnlyList<SurfaceLayerPlanInput> LayersOf(
        ResolvedMaterial? material, SurfaceLightState? light, float? blurPerDepth,
        out IReadOnlyList<string> issues)
    {
        if (material is null)
        {
            issues = Array.Empty<string>();
            return Array.Empty<SurfaceLayerPlanInput>();
        }

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var layers = new List<SurfaceLayerPlanInput>(specs.Count);
        List<string>? layerIssues = null;
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Kind == LayerPrimitive.Stroke && !spec.HasColor && spec.Width <= 0f)
            {
                // 多描边材质里被抑制的非主描边层：不进计划（声明已在 ResolvedLayerSpecProjection 记账）。
                (layerIssues ??= new List<string>()).Add(spec.Role + ":border-multi-stroke-emulated");
                continue;
            }

            if (!TryOpOf(spec.Kind, out var op))
            {
                (layerIssues ??= new List<string>()).Add(spec.Role + ":" + spec.Primitive);
                continue;
            }

            layers.Add(new SurfaceLayerPlanInput(
                op,
                spec.Role + "#" + i,
                spec.Z,
                ParamsOf(spec, light, blurPerDepth),
                1f));
        }

        issues = layerIssues is null ? Array.Empty<string>() : layerIssues;
        return layers;
    }

    /// <summary>图元 → 算子（闭合表；表外 ⇒ false，由调用方记层问题）。</summary>
    private static bool TryOpOf(LayerPrimitive kind, out SurfaceDrawOp op)
    {
        switch (kind)
        {
            case LayerPrimitive.Fill:
            case LayerPrimitive.Gradient:
                op = SurfaceDrawOp.Fill;
                return true;
            case LayerPrimitive.Stroke:
                op = SurfaceDrawOp.Stroke;
                return true;
            case LayerPrimitive.Shadow:
                op = SurfaceDrawOp.OuterShadow;
                return true;
            case LayerPrimitive.InnerShadow:
                op = SurfaceDrawOp.InnerShadow;
                return true;
            case LayerPrimitive.Backdrop:
                op = SurfaceDrawOp.Blur;
                return true;
            case LayerPrimitive.Specular:
                op = SurfaceDrawOp.Tint;
                return true;
            case LayerPrimitive.Texture:
            case LayerPrimitive.Decal:
                op = SurfaceDrawOp.Image;
                return true;
            default:
                op = default;
                return false;
        }
    }

    /// <summary>层参数投影（缺值 ⇒ null，不补默认；执行器据此不再猜）。</summary>
    /// <param name="spec">已解析层事实。</param>
    /// <param name="light">本卡光态（specular 的受光角来源；null ⇒ 用声明角）。</param>
    /// <param name="blurPerDepth">随深度模糊系数（仅 backdrop 层；null ⇒ 用层声明兜底）。</param>
    private static SurfaceDrawParams ParamsOf(ResolvedLayerSpec spec, SurfaceLightState? light, float? blurPerDepth)
        => new(
            ColorArgb: spec.HasColor ? spec.ColorArgb : null,
            WidthDip: spec.Width > 0f ? spec.Width : null,
            RadiusDip: spec.RadiusDeclared > 0f ? spec.RadiusDeclared : null,
            BlurSigmaDip: BlurSigmaDipsOf(spec, blurPerDepth),
            OffsetXDip: spec.OffsetX != 0f ? spec.OffsetX : null,
            OffsetYDip: spec.OffsetY != 0f ? spec.OffsetY : null,
            SpreadDip: spec.Spread != 0f ? spec.Spread : null,
            Strength: spec.Strength is > 0f and <= 1f ? spec.Strength : null,
            Gradient: GradientOf(spec),
            // specular：受光角取运行时光态（与 legacy PaintEdgeHighlight/PaintSpotHighlight 同一换算）；
            // 其余图元仍用声明角（渐变方向是声明事实）。
            AngleDeg: spec.Kind == LayerPrimitive.Specular && light is { HasValue: true } lightState
                ? SurfaceShadingMath.ToGdiAngle(lightState.Angle)
                : spec.Angle,
            Mode: spec.Mode,
            AssetKey: spec.Asset.Length > 0 ? spec.Asset : null,
            Sides: spec.Sides);

    /// <summary>
    /// backdrop 层模糊 σ：厚度 × <c>glass_blur_per_depth</c> 为运行时真值；无厚度/无系数才用层声明值
    /// （HTML 无几何计划 / 纯 GDI 预览没有令牌，此时层声明是唯一可用输入）。
    /// </summary>
    private static float? BlurSigmaDipsOf(ResolvedLayerSpec spec, float? blurPerDepth)
    {
        if (spec.Kind == LayerPrimitive.Backdrop
            && spec.Thickness is { } thickness && thickness > 0f
            && blurPerDepth is { } perDepth && perDepth > 0f)
        {
            return SurfaceGlassCompositionMath.BlurSigmaOf(thickness, perDepth);
        }

        return spec.Blur > 0f ? spec.Blur : null;
    }

    private static IReadOnlyList<SurfaceGradientStop>? GradientOf(ResolvedLayerSpec spec)
    {
        var stops = spec.Gradient.Stops;
        if (spec.Kind != LayerPrimitive.Gradient || stops.Count == 0) return null;

        var converted = new SurfaceGradientStop[stops.Count];
        for (var i = 0; i < stops.Count; i++)
        {
            converted[i] = new SurfaceGradientStop(stops[i].Position, stops[i].Argb);
        }

        return converted;
    }
}
