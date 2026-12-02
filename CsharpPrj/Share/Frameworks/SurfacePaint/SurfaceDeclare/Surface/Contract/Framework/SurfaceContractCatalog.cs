#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using UiBackend;

namespace SurfaceMaterial.Framework;

/// <summary>
/// 声明契约目录（L1 配置接线）：把既有 <c>appearance.ushar</c> / 控件族 / 载体能力投影成
/// <see cref="SurfaceMaterialSpec"/>、<see cref="SurfaceBinding"/>、<see cref="CarrierCapabilitySpec"/>。
/// <para>本类只读声明，不做材质解析、背板采样、模糊或合成；下游解析/场/合成层按 <see cref="SurfaceMaterialSpec.MaterialId"/> 读取。</para>
/// <para>未装载声明 ⇒ <see cref="Empty"/>（查询返回 null，调用方显式降级，不伪造 supported）。</para>
/// </summary>
public sealed class SurfaceContractCatalog
{
    /// <summary>空目录（未装载声明；不是「声明为空」）。</summary>
    public static readonly SurfaceContractCatalog Empty = new(
        new Dictionary<string, SurfaceMaterialSpec>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceBinding>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, CarrierCapabilitySpec>(StringComparer.OrdinalIgnoreCase),
        SurfaceBudgetSpec.Default,
        Array.Empty<string>());

    /// <summary>当前生效目录（未发布 = <see cref="Empty"/>）。</summary>
    public static SurfaceContractCatalog Current { get; private set; } = Empty;

    private readonly IReadOnlyDictionary<string, SurfaceMaterialSpec> _materials;
    private readonly IReadOnlyDictionary<string, SurfaceBinding> _bindings;
    private readonly IReadOnlyDictionary<string, CarrierCapabilitySpec> _carriers;
    private readonly IReadOnlyList<string> _inputProfileIssues;

    private SurfaceContractCatalog(
        IReadOnlyDictionary<string, SurfaceMaterialSpec> materials,
        IReadOnlyDictionary<string, SurfaceBinding> bindings,
        IReadOnlyDictionary<string, CarrierCapabilitySpec> carriers,
        SurfaceBudgetSpec budget,
        IReadOnlyList<string> issues)
    {
        _materials = materials;
        _bindings = bindings;
        _carriers = carriers;
        Budget = budget;
        Issues = issues;
        _inputProfileIssues = InputSurfaceProfiles.Validate();
    }

    /// <summary>本声明生效的预算（来自 <c>surface_engine_quality</c>；缺省 = 平衡档）。</summary>
    public SurfaceBudgetSpec Budget { get; }

    /// <summary>声明引用完整性问题（层/回退材质/绑定材质缺失；空 = 全部可解析）。</summary>
    public IReadOnlyList<string> Issues { get; }

    /// <summary>全部材质（声明序）。</summary>
    public IEnumerable<SurfaceMaterialSpec> Materials => _materials.Values;

    /// <summary>全部控件绑定（声明序）。</summary>
    public IEnumerable<SurfaceBinding> Bindings => _bindings.Values;

    /// <summary>全部载体能力（声明序）。</summary>
    public IEnumerable<CarrierCapabilitySpec> Carriers => _carriers.Values;

    /// <summary>
    /// 全部输入面语义 profile（5 个；27 个部件行）。
    /// <para>与 <see cref="Bindings"/> 共用 <c>ComponentId</c> 空间：绑定提供 face，profile 提供 Content/Chrome 部件。</para>
    /// </summary>
    public IReadOnlyCollection<InputSurfaceProfile> InputProfiles => InputSurfaceProfiles.All;

    /// <summary>输入 profile 结构自检问题（空 = 5 profile / 27 部件 / 各部件结构合法）。</summary>
    public IReadOnlyList<string> InputProfileIssues => _inputProfileIssues;

    /// <summary>按语义 id 取输入 profile（未登记 ⇒ null）。</summary>
    /// <param name="componentId">语义 profile id（如 <c>field.text.single</c>）。</param>
    public InputSurfaceProfile? InputProfile(string? componentId) => InputSurfaceProfiles.Profile(componentId);

    /// <summary>发布目录（唯一写入口；null = 回到空目录）。</summary>
    /// <param name="catalog">目录。</param>
    public static void Publish(SurfaceContractCatalog? catalog) => Current = catalog ?? Empty;

    /// <summary>回到空目录（卸载/测试隔离）。</summary>
    public static void Reset() => Current = Empty;

    /// <summary>
    /// 从已装载的声明投影目录（唯一构建点）。
    /// <para>材质/载体来自 <paramref name="program"/>；绑定来自控件族登记（同一份族表，不另建第二份）。</para>
    /// </summary>
    /// <param name="program">表面声明程序。</param>
    public static SurfaceContractCatalog From(SurfaceProgramDeclaration? program)
    {
        if (program is null || !program.IsDeclared) return Empty;

        var issues = new List<string>();
        var materials = BuildMaterials(program, issues);
        var carriers = BuildCarriers(program);
        var bindings = BuildBindings(program, materials, issues);
        var quality = SurfaceFrameBudget.ParseQuality(
            program.Settings.TryGetValue("surface_engine_quality", out var text) ? text : null);
        return new SurfaceContractCatalog(
            materials, bindings, carriers, SurfaceBudgetSpec.FromQuality(quality), issues);
    }

    /// <summary>按材质 id 取声明（未登记 ⇒ null）。</summary>
    /// <param name="materialId">材质 id。</param>
    public SurfaceMaterialSpec? Material(string? materialId)
        => materialId is not null && _materials.TryGetValue(materialId, out var spec) ? spec : null;

    /// <summary>按目标选择器取绑定（未登记 ⇒ null）。</summary>
    /// <param name="targetSelector">目标选择器。</param>
    public SurfaceBinding? Binding(string? targetSelector)
        => targetSelector is not null && _bindings.TryGetValue(targetSelector, out var spec) ? spec : null;

    /// <summary>按载体 id 取能力（未登记 ⇒ null）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public CarrierCapabilitySpec? Carrier(string? carrierId)
        => carrierId is not null && _carriers.TryGetValue(carrierId, out var spec) ? spec : null;

    private static IReadOnlyDictionary<string, SurfaceMaterialSpec> BuildMaterials(
        SurfaceProgramDeclaration program, List<string> issues)
    {
        var materials = new Dictionary<string, SurfaceMaterialSpec>(StringComparer.Ordinal);
        var states = StatesOf(program);
        foreach (var pair in program.Materials)
        {
            var declared = pair.Value;
            var layers = new List<SurfaceLayerSpec>(declared.Layers.Count);
            foreach (var layerName in declared.Layers.Values)
            {
                if (program.Layers.TryGetValue(layerName, out var layer))
                {
                    layers.Add(layer);
                }
                else
                {
                    issues.Add("material:" + pair.Key + ":layer-missing:" + layerName);
                }
            }

            if (declared.Fallback.Length > 0 && !program.Materials.ContainsKey(declared.Fallback))
                issues.Add("material:" + pair.Key + ":fallback-missing:" + declared.Fallback);

            materials[pair.Key] = new SurfaceMaterialSpec(
                pair.Key,
                layers,
                states,
                OpticalOf(declared),
                declared.Fallback,
                RequirementOf(declared));
        }

        return materials;
    }

    private static IReadOnlyDictionary<string, CarrierCapabilitySpec> BuildCarriers(SurfaceProgramDeclaration program)
    {
        var carriers = new Dictionary<string, CarrierCapabilitySpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in program.Carriers)
        {
            var carrier = pair.Value;
            var composition = SurfaceCompositionWords.Parse(
                program.Settings.TryGetValue("carrier_" + carrier.Id + "_composition", out var word) ? word : null);
            var channel = ChannelOf(carrier.Dialect);

            var primitives = new Dictionary<LayerPrimitive, PrimitiveCap>();
            foreach (var primitive in Enum.GetValues<LayerPrimitive>())
            {
                var primitiveWord = PrimitiveWord(primitive);
                if (primitiveWord.Length == 0) continue;
                var state = StateOf(carrier, channel, primitiveWord);
                primitives[primitive] = new PrimitiveCap(
                    primitive,
                    LevelOf(state),
                    PreservesAlpha(channel, state),
                    state == CapabilityState.Supported ? string.Empty : "carrier-primitive:" + primitiveWord);
            }

            carriers[carrier.Id] = new CarrierCapabilitySpec(
                carrier.Id,
                composition.Mode,
                composition.AlphaMode,
                composition.SupportsOwnerDraw,
                composition.SupportsGpuComposition,
                composition.SupportsDesktopBackdrop,
                OutletsOf(carrier.Dialect),
                primitives,
                BackdropKindsOf(composition));
        }

        return carriers;
    }

    private static IReadOnlyDictionary<string, SurfaceBinding> BuildBindings(
        SurfaceProgramDeclaration program,
        IReadOnlyDictionary<string, SurfaceMaterialSpec> materials,
        List<string> issues)
    {
        var bindings = new Dictionary<string, SurfaceBinding>(StringComparer.OrdinalIgnoreCase);
        var profile = program.EffectiveProfile(program.ActiveProfile);
        foreach (var family in SurfaceControlFamilyRegistry.Families)
        {
            var participation = ParticipationOf(family.Strategy);
            var materialId = MaterialOf(profile, family.MaterialSlot);
            if (!materials.ContainsKey(materialId))
                issues.Add("binding:" + family.TypeKey + ":material-missing:" + materialId);

            bindings[family.TypeKey] = new SurfaceBinding(
                family.TypeKey,
                materialId,
                family.MaterialSlot,
                participation,
                OutletOf(participation, family.Strategy),
                family.FallbackPolicy,
                family.MinimumStep,
                family.StyleRole,
                family.Content,
                family.ComponentId);
        }

        return bindings;
    }

    private static string MaterialOf(SurfaceProfileSpec? profile, string slot)
    {
        if (profile is not null && profile.Materials.TryGetValue(slot, out var materialId)
            && materialId.Length > 0)
        {
            return materialId;
        }

        // 槽名只是默认绑定值：没有档级映射时保留槽名，由下游显式降级（不伪造材质）。
        return slot;
    }

    private static SurfaceParticipation ParticipationOf(SurfaceStrategy strategy)
        => strategy switch
        {
            SurfaceStrategy.OwnerDrawContainer => SurfaceParticipation.Owned,
            SurfaceStrategy.CustomPaint => SurfaceParticipation.Owned,
            SurfaceStrategy.PropertyFace => SurfaceParticipation.Borrowed,
            SurfaceStrategy.InheritParent => SurfaceParticipation.Inherited,
            _ => SurfaceParticipation.Platform,
        };

    private static UiWriteOutlet OutletOf(SurfaceParticipation participation, SurfaceStrategy strategy)
    {
        if (participation is SurfaceParticipation.Platform or SurfaceParticipation.Inherited)
            return UiWriteOutlet.Platform;
        if (strategy is SurfaceStrategy.CustomPaint or SurfaceStrategy.OwnerDrawContainer)
            return UiWriteOutlet.CompositeSlice;
        return UiWriteOutlet.ControlBackColor;
    }

    private static SurfaceStateMap StatesOf(SurfaceProgramDeclaration program)
    {
        if (program.States.Count == 0) return SurfaceStateMap.Empty;
        var extra = new Dictionary<SurfaceStateId, SurfaceMaterialOverride>();
        foreach (var name in program.States)
        {
            var state = SurfaceStateIds.Parse(name);
            if (state != SurfaceStateId.Unknown && !extra.ContainsKey(state))
                extra[state] = SurfaceMaterialOverride.Empty;
        }

        return SurfaceStateMap.Empty with { Extra = extra };
    }

    private static SurfaceGlassRequirement RequirementOf(
        Share.Conversation.Rendering.Surface.SurfaceMaterialDeclaration declared)
    {
        if (declared.Requires.TryGetValue("backdrop", out var backdrop) && IsTrue(backdrop))
            return SurfaceGlassRequirement.RequireGlassFace;
        return declared.Fallback.Length > 0
            ? SurfaceGlassRequirement.AllowSolid
            : SurfaceGlassRequirement.NonGlass;
    }

    private static SurfaceOpticalSpec? OpticalOf(
        Share.Conversation.Rendering.Surface.SurfaceMaterialDeclaration declared)
    {
        var thickness = FloatOf(declared.Values, "thickness") ?? FloatOf(declared.Values, "thickness_dip");
        var ior = FloatOf(declared.Values, "ior");
        var tint = StringOf(declared.Values, "tint");
        var blurPerDepth = FloatOf(declared.Values, "blur_per_depth");
        var fresnel = FloatOf(declared.Values, "fresnel");
        var dispersion = FloatOf(declared.Values, "dispersion");

        if (thickness is null && ior is null && tint.Length == 0
            && blurPerDepth is null && fresnel is null && dispersion is null)
        {
            return null;
        }

        return new SurfaceOpticalSpec(
            thickness ?? 0f,
            ior,
            new SurfaceTint(tint),
            blurPerDepth,
            fresnel,
            dispersion);
    }

    private static string ChannelOf(string dialect) => dialect.ToLowerInvariant() switch
    {
        "css" => "css",
        "gdi" => "draw",
        _ => "draw",
    };

    private static CapabilityState StateOf(SurfaceCarrierSpec carrier, string channel, string primitive)
    {
        if (carrier.Caps.TryGetValue(channel + "_" + primitive, out var channelValue))
            return CapabilityStates.Parse(channelValue);

        if (string.Equals(channel, "draw", StringComparison.Ordinal)
            && carrier.Caps.TryGetValue(primitive, out var value))
        {
            return CapabilityStates.Parse(value);
        }

        return CapabilityState.Unsupported;
    }

    private static UiCapabilityLevel LevelOf(CapabilityState state) => state switch
    {
        CapabilityState.Supported => UiCapabilityLevel.Supported,
        CapabilityState.Emulated => UiCapabilityLevel.Emulated,
        _ => UiCapabilityLevel.Unsupported,
    };

    private static bool PreservesAlpha(string channel, CapabilityState state)
        => state != CapabilityState.Unsupported
           && !string.Equals(channel, "property", StringComparison.Ordinal);

    private static string PrimitiveWord(LayerPrimitive primitive) => primitive switch
    {
        LayerPrimitive.Fill => "fill",
        LayerPrimitive.Gradient => "gradient",
        LayerPrimitive.Stroke => "stroke",
        LayerPrimitive.InnerShadow => "innerShadow",
        LayerPrimitive.Backdrop => "backdrop",
        LayerPrimitive.Specular => "specular",
        LayerPrimitive.Texture => "texture",
        _ => string.Empty,
    };

    private static IReadOnlyDictionary<UiWriteOutlet, OutletCap> OutletsOf(string dialect)
    {
        var outlets = new Dictionary<UiWriteOutlet, OutletCap>();
        switch (dialect.ToLowerInvariant())
        {
            case "css":
                Add(UiWriteOutlet.CssBackground, true, string.Empty);
                Add(UiWriteOutlet.WebViewController, false, "carrier-webview-controller-opaque");
                break;
            case "gdi":
                Add(UiWriteOutlet.CompositeSlice, true, string.Empty);
                Add(UiWriteOutlet.BitmapFace, true, string.Empty);
                Add(UiWriteOutlet.ControlBackColor, false, "precomposite-opaque");
                Add(UiWriteOutlet.Platform, false, "platform-native");
                break;
            default:
                Add(UiWriteOutlet.Platform, false, "platform-native");
                break;
        }

        return outlets;

        void Add(UiWriteOutlet outlet, bool acceptsAlpha, string reason)
            => outlets[outlet] = new OutletCap(acceptsAlpha, reason);
    }

    private static IReadOnlySet<SurfaceBackdropKind> BackdropKindsOf(SurfaceCompositionCapability composition)
    {
        var kinds = new HashSet<SurfaceBackdropKind> { SurfaceBackdropKind.None };
        if (composition.SupportsDesktopBackdrop)
        {
            kinds.Add(SurfaceBackdropKind.ScreenCapture);
            // 新词表的桌面捕获与 ScreenCapture 同义，必须在白名单内，否则新来源被判不可交付。
            kinds.Add(SurfaceBackdropKind.Desktop);
        }

        if (composition.SupportsOwnerDraw)
        {
            kinds.Add(SurfaceBackdropKind.ParentSnapshot);
            // 父面板合成 / 整窗合成同为控件树快照，能力由 owner-draw 决定。
            kinds.Add(SurfaceBackdropKind.ParentComposite);
            kinds.Add(SurfaceBackdropKind.WindowComposite);
        }

        if (composition.SupportsGpuComposition) kinds.Add(SurfaceBackdropKind.EngineTexture);
        if (composition.Mode is SurfaceCompositionMode.EngineComposition or SurfaceCompositionMode.DirectComposition)
        {
            kinds.Add(SurfaceBackdropKind.PageContent);
            // 声明页场是页内内容层的新名字，必须与 PageContent 同进白名单。
            kinds.Add(SurfaceBackdropKind.PageField);
        }

        return kinds;
    }

    private static bool IsTrue(string? text)
        => text is not null
           && (text.Equals("true", StringComparison.OrdinalIgnoreCase)
               || text.Equals("1", StringComparison.OrdinalIgnoreCase)
               || text.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static string StringOf(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) ? value?.Trim() ?? string.Empty : string.Empty;

    private static float? FloatOf(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var text)
           && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
