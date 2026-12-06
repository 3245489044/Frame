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
        var glassSpec = request.Facts?.Glass.Spec;
        var glass = GlassOf(request, capability, backdrop);
        var specs = ResolvedLayerSpecProjection.ParseCached(material?.Layers).Specs;
        var layers = LayersOf(
            material, specs, request.Light, glassSpec, SurfaceBlurSigmaRead.Delivery, out var layerIssues);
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

        var result = new SurfaceFramePlanRequest(
            string.IsNullOrEmpty(request.Plan.Carrier) ? "winforms" : request.Plan.Carrier,
            view,
            new SurfaceDipSize(clip.Width, clip.Height),
            SurfacePageFieldPlanInput.Unavailable("page-field-outside-card-request"),
            new[] { face },
            capability);
        SurfaceFrameRequestMaterialFacts.Attach(result, material, glassSpec);
        return result;
    }

    /// <summary>
    /// 单个材质 → 单面计划请求（HTML 无几何上界；bounds/clip 为空，只用于材质层投影）。
    /// </summary>
    /// <param name="material">已解析材质。</param>
    /// <param name="capability">载体能力集（HTML = 支持背板与全部算子）。</param>
    public static SurfaceFramePlanRequest FromMaterial(
        ResolvedMaterial material, SurfaceOpCapability capability)
        => FromMaterial(material, capability, glassSpec: null);

    /// <summary>
    /// 单个材质 → 单面计划请求（带玻璃交付结论）：σ 的唯一真值在计划参数里，执行器不再回读规格。
    /// </summary>
    /// <param name="material">已解析材质。</param>
    /// <param name="capability">载体能力集。</param>
    /// <param name="glassSpec">玻璃交付结论（已按算路 <c>ForDelivery</c>；null ⇒ 用层声明值）。</param>
    public static SurfaceFramePlanRequest FromMaterial(
        ResolvedMaterial material, SurfaceOpCapability capability, SurfaceGlassSpec? glassSpec)
        => FromMaterial(material, ResolvedLayerSpecProjection.ParseCached(material.Layers), capability, glassSpec);

    /// <summary>使用已解析层集构建计划；统一文档入口不得再次解析原始层。</summary>
    public static SurfaceFramePlanRequest FromMaterial(
        ResolvedMaterial material,
        ResolvedLayerSpecSet parsed,
        SurfaceOpCapability capability,
        SurfaceGlassSpec? glassSpec)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(capability);

        var layers = LayersOf(
            material, parsed.Specs, null, glassSpec, SurfaceBlurSigmaRead.Delivery, out var layerIssues);
        var radius = parsed.MaterialRadius;
        var glass = GlassOfMaterial(material, capability);
        var face = new SurfaceFacePlanInput(
            material.Slot, material.MaterialId, SurfaceDipRect.Empty, SurfaceDipRect.Empty,
            radius, 0, glass, layers, layerIssues);

        return new SurfaceFramePlanRequest(
            "html", string.Empty, SurfaceDipSize.Empty,
            SurfacePageFieldPlanInput.Unavailable("page-field-not-in-material-plan"),
            new[] { face }, capability);
    }

    /// <summary>
    /// 缺面回退面 → 单面计划请求（载体自备页场）：只装配回退面确实要落的光学步骤。
    /// <para>步骤 = 背板模糊（σ 取<see cref="SurfaceBlurSigmaRead.Declaration"/>，不继承引擎「无背板」的摘除）
    /// → 声明填充 → 菲涅尔润边（内沿）→ 声明主描边；具体像素由 <c>GdiFrameRasterizer</c> 落，本类不画。</para>
    /// </summary>
    /// <param name="material">已解析材质。</param>
    /// <param name="glassSpec">玻璃规格（润边强度/染色；<c>null</c> ⇒ 不落润边）。</param>
    /// <param name="boundsDip">面矩形（DIP；GDI 执行器以像素目标为准，此处只承载几何事实）。</param>
    /// <param name="clipDip">裁剪矩形（DIP）。</param>
    /// <param name="backdropSampled">载体是否自备可采样页场（true ⇒ 保留 Blur，false ⇒ 由 Planner 丢弃/降级）。</param>
    /// <param name="fillArgb">声明填充（已由载体按 <c>UiMaterialFillPolicy</c> 选中）。</param>
    public static SurfaceFramePlanRequest FromEmulatedFace(
        ResolvedMaterial material,
        SurfaceGlassSpec? glassSpec,
        SurfaceDipRect boundsDip,
        SurfaceDipRect clipDip,
        bool backdropSampled,
        int fillArgb)
    {
        ArgumentNullException.ThrowIfNull(material);

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var sigmaDip = SurfaceBlurSigma.ResolveDip(
            glassSpec, specs, SurfaceBlurSigmaRead.Declaration);
        var layers = new List<SurfaceLayerPlanInput>(4);

        if (sigmaDip > 0f)
        {
            layers.Add(new SurfaceLayerPlanInput(
                SurfaceDrawOp.Blur, "emulated:backdrop", 0,
                new SurfaceDrawParams(BlurSigmaDip: sigmaDip)));
        }

        layers.Add(new SurfaceLayerPlanInput(
            SurfaceDrawOp.Fill, "emulated:fill", 1,
            new SurfaceDrawParams(ColorArgb: fillArgb)));

        var stroke = SurfaceMaterialFace.DeclaredStroke(material);
        var strokeWidthDip = stroke is { HasVisibleWidth: true } ? stroke.Widths.Max : 0f;

        if (glassSpec is { } spec && spec.FresnelStrength > 0f
            && spec.EffectActive(SurfaceGlassFeature.Fresnel))
        {
            var rimRgb = spec.TintArgb & 0x00FFFFFF;
            if (rimRgb == 0) rimRgb = 0x00FFFFFF;
            var rimAlpha = (int)Math.Round(
                Math.Clamp(spec.FresnelStrength, 0f, 1f) * 255f, MidpointRounding.AwayFromZero);
            var rimWidthDip = Math.Max(1f, strokeWidthDip <= 0f ? 1f : strokeWidthDip);
            layers.Add(new SurfaceLayerPlanInput(
                SurfaceDrawOp.Tint, "emulated:rim", 2,
                new SurfaceDrawParams(
                    ColorArgb: (rimAlpha << 24) | rimRgb,
                    WidthDip: strokeWidthDip + rimWidthDip,
                    Mode: "inner")));
        }

        if (stroke is { HasVisibleWidth: true } declared)
        {
            var argb = declared.Colors.Left;
            if (((argb >> 24) & 0xFF) > 0)
            {
                layers.Add(new SurfaceLayerPlanInput(
                    SurfaceDrawOp.Stroke, "emulated:stroke", 3,
                    new SurfaceDrawParams(ColorArgb: argb, WidthDip: declared.Widths.Max)));
            }
        }

        var glass = new SurfaceGlassPlanInput(
            true,
            backdropSampled
                ? SurfaceBackdropPlanFact.SampledWith("emulated-face")
                : SurfaceBackdropPlanFact.None,
            new[] { SurfaceDrawOp.Blur, SurfaceDrawOp.Tint });
        var face = new SurfaceFacePlanInput(
            material.Slot, material.MaterialId, boundsDip, clipDip,
            ResolvedLayerSpecProjection.ParseCached(material.Layers).MaterialRadius,
            0, glass, layers);

        return new SurfaceFramePlanRequest(
            "winforms", string.Empty, new SurfaceDipSize(boundsDip.Width, boundsDip.Height),
            SurfacePageFieldPlanInput.Unavailable("emulated-face"),
            new[] { face }, SurfaceOpCapability.Full);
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

        // 身份唯一读 SurfaceGlassIdentity（FlatOnly 之外才是玻璃面），不再用 Tier 比较另判一次。
        if (!spec.Identity.IsGlass()) return SurfaceGlassPlanInput.Opaque;

        // 背板键只由「本面真的可采样」给出（与载体能力解耦）：能力说不支持背板时，
        // 计划阶段按 BackdropFallbacks 降级；能力说支持但本面无来源时同样按事实降级。
        return new SurfaceGlassPlanInput(true, backdrop, OpticalOpsOf(capability));
    }

    /// <summary>
    /// HTML 材质 → 玻璃事实（无宿主合成事实时的**唯一投影**）：层栈里真有 <c>backdrop</c> 层即玻璃面。
    /// <para>判据与契约汇总同源（<see cref="SurfaceCapabilityContract.HasBackdropLayer"/>），不按材质名猜。
    /// HTML 的背板是同一文档的页内内容（声明 <c>carrier_html_backdrop=page-content</c>），恒可采样；
    /// 因此必须给出可采样事实而不是 <see cref="SurfaceGlassPlanInput.Opaque"/>，否则 Planner 会把
    /// <see cref="SurfaceDrawOp.Blur"/> 按背板缺失降级成 <see cref="SurfaceDrawOp.Tint"/>，CSS 侧静默产 0 条规则。</para>
    /// </summary>
    private static SurfaceGlassPlanInput GlassOfMaterial(
        ResolvedMaterial material, SurfaceOpCapability capability)
    {
        if (!SurfaceCapabilityContract.HasBackdropLayer(material)) return SurfaceGlassPlanInput.Opaque;

        return new SurfaceGlassPlanInput(
            true,
            SurfaceBackdropPlanFact.SampledWith("material:" + material.MaterialId),
            OpticalOpsOf(capability));
    }

    /// <summary>玻璃光学项筛选（**唯一实现**）：能力集里哪些算子属于玻璃光学项。两个投影共用。</summary>
    /// <param name="capability">载体算子能力集。</param>
    private static IReadOnlyList<SurfaceDrawOp> OpticalOpsOf(SurfaceOpCapability capability)
    {
        var optical = new List<SurfaceDrawOp>(2);
        for (var i = 0; i < capability.AvailableOps.Count; i++)
        {
            var op = capability.AvailableOps[i];
            if (op is SurfaceDrawOp.Blur or SurfaceDrawOp.Tint) optical.Add(op);
        }

        return optical;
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
    /// <param name="material">已解析材质（null ⇒ 空）。</param>
    /// <param name="light">本卡光态。</param>
    /// <param name="glassSpec">玻璃规格（σ 解析的唯一输入之一）。</param>
    /// <param name="sigmaRead">σ 读取口径（正常路径 = 交付结论）。</param>
    /// <param name="issues">层投影问题。</param>
    private static IReadOnlyList<SurfaceLayerPlanInput> LayersOf(
        ResolvedMaterial? material,
        IReadOnlyList<ResolvedLayerSpec> specs,
        SurfaceLightState? light, SurfaceGlassSpec? glassSpec,
        SurfaceBlurSigmaRead sigmaRead, out IReadOnlyList<string> issues)
    {
        if (material is null)
        {
            issues = Array.Empty<string>();
            return Array.Empty<SurfaceLayerPlanInput>();
        }

        // σ 的唯一解析入口：一次求出本卡的背板模糊 σ（DIP），后续逐层只搬运，不再各算一份。
        var backdropSigmaDip = SurfaceBlurSigma.ResolveDip(glassSpec, specs, sigmaRead);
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
                ParamsOf(spec, light, backdropSigmaDip),
                1f,
                OwnerOf(spec.Kind)));
        }

        issues = layerIssues is null ? Array.Empty<string>() : layerIssues;
        return layers;
    }

    /// <summary>图元 → 唯一投影出口。降级只换 Op，不换 Owner；HTML 不得对同一层再做第二次翻译。</summary>
    private static SurfaceProjectionOwner OwnerOf(LayerPrimitive kind)
        => kind switch
        {
            LayerPrimitive.Stroke or LayerPrimitive.Shadow or LayerPrimitive.InnerShadow or LayerPrimitive.Specular
                => SurfaceProjectionOwner.BorderModel,
            LayerPrimitive.Texture or LayerPrimitive.Decal => SurfaceProjectionOwner.Texture,
            _ => SurfaceProjectionOwner.Frame,
        };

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
    /// <param name="backdropSigmaDip">本卡背板模糊 σ（DIP；唯一解析入口的产物，仅 backdrop 层使用）。</param>
    private static SurfaceDrawParams ParamsOf(
        ResolvedLayerSpec spec, SurfaceLightState? light, float backdropSigmaDip)
        => new(
            ColorArgb: spec.HasColor ? spec.ColorArgb : null,
            WidthDip: spec.Width > 0f ? spec.Width : null,
            RadiusDip: spec.RadiusDeclared > 0f ? spec.RadiusDeclared : null,
            BlurSigmaDip: spec.Kind == LayerPrimitive.Backdrop
                ? (backdropSigmaDip > 0f ? backdropSigmaDip : null)
                : (spec.Blur > 0f ? spec.Blur : null),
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

    private static IReadOnlyList<SurfaceGradientStop>? GradientOf(ResolvedLayerSpec spec)
    {
        var stops = spec.Gradient.Stops;
        if (spec.Kind != LayerPrimitive.Gradient || stops.Count == 0) return null;

        var converted = new SurfaceGradientStop[stops.Count];
        for (var i = 0; i < stops.Count; i++)
        {
            // 计划模型只有归一化 Offset，没有 HasPosition：未声明位置必须在这里补均匀分布，
            // 不能把 GradientStop.Position 的缺省 0 当成显式 0%（否则 HTML/GDI 色标全堆在起点）。
            var offset = stops[i].HasPosition || stops.Count == 1
                ? stops[i].Position
                : i / (float)(stops.Count - 1);
            converted[i] = new SurfaceGradientStop(offset, stops[i].Argb);
        }

        return converted;
    }
}
