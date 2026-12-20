#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint.Carrier;

/// <summary>控件面解析使用的载体档（与能力事实同轴，不另造载体枚举）。</summary>
public enum SurfaceCarrierProfile
{
    /// <summary>WinForms 自绘/合成通道（owner-draw、整窗合成、自绘外壳）。</summary>
    WinFormsDraw = 0,

    /// <summary>WinForms 属性通道（Control.BackColor / ForeColor）。</summary>
    WinFormsProperty = 1,

    /// <summary>HTML/CSS 载体（页内令牌面）。</summary>
    HtmlCss = 2,
}

/// <summary>控件面解析结局（闭合两态：拿到显式材质，或显式不支持）。</summary>
public enum SurfaceControlFaceState
{
    /// <summary>有显式材质可落笔。</summary>
    Material = 0,

    /// <summary>显式不支持（fail-closed，必须带原因）。</summary>
    ExplicitUnsupported = 1,
}

/// <summary>原生控件面策略（禁止系统白底孤岛）。</summary>
public enum SurfaceNativeFacePolicy
{
    /// <summary>无需原生面策略。</summary>
    None = 0,

    /// <summary>由载体自绘/合成承接面。</summary>
    OwnerDraw = 1,

    /// <summary>属性通道投影材质面。</summary>
    Property = 2,

    /// <summary>原生控件显式落平底色 + 前景 token（TextBox/ListView/ComboBox 等）。</summary>
    NativeFlat = 3,
}

/// <summary>
/// 控件角色 × 载体能力 → 解析后面（C4 唯一表项）。
/// <para>输出必须是显式 <see cref="Material"/>（非空）或 <see cref="ExplicitUnsupported"/> 带原因；
/// 禁止静默回落成无面或系统色。</para>
/// <para>字段语义：<see cref="ForegroundToken"/> 为声明令牌 id（如 <c>text_primary</c>），
/// <see cref="ForegroundCssVar"/> 是其在 HTML 声明面的 CSS 变量名，供 <see cref="SurfaceContrastGate"/> 复核。</para>
/// </summary>
public sealed record SurfaceControlFace(
    string ControlType,
    string SurfaceSlot,
    SurfaceCarrierProfile Carrier,
    SurfaceControlFaceState State,
    string Material,
    string ForegroundToken,
    SurfaceNativeFacePolicy NativeFace,
    string Reason)
{
    /// <summary>是否拿到显式材质。</summary>
    public bool IsMaterial
        => State == SurfaceControlFaceState.Material && Material.Length > 0;

    /// <summary>是否显式不支持。</summary>
    public bool IsUnsupported => State == SurfaceControlFaceState.ExplicitUnsupported;

    /// <summary>HTML 声明面的前景变量名（无令牌 ⇒ 空串）。</summary>
    public string ForegroundCssVar
        => ForegroundToken.Length == 0 ? string.Empty : CssVariableFor(ForegroundToken);

    /// <summary>令牌 id → HTML 声明面 CSS 变量名（单源映射）。</summary>
    /// <param name="tokenId">令牌 id。</param>
    public static string CssVariableFor(string tokenId)
        => tokenId switch
        {
            "text_primary" => "--fg",
            "text_muted" => "--muted",
            "text_muted_sunken" => "--muted",
            "accent_primary" => "--accent",
            _ => string.Empty,
        };

    /// <summary>按控件角色 × 槽 × 载体档解析面（fail-closed）。</summary>
    /// <param name="controlType">控件/部件类型键（不区分大小写）。</param>
    /// <param name="surfaceSlot">材质槽（空 ⇒ 取族声明的槽）。</param>
    /// <param name="carrier">载体档。</param>
    public static SurfaceControlFace Resolve(
        string controlType,
        string? surfaceSlot,
        SurfaceCarrierProfile carrier)
    {
        var typeKey = (controlType ?? string.Empty).Trim().ToLowerInvariant();
        var slot = (surfaceSlot ?? string.Empty).Trim();
        var family = SurfaceControlFamilyRegistry.For(typeKey);

        if (typeKey.Length == 0)
            return Unsupported(controlType ?? string.Empty, slot, carrier, "control-type-empty");

        if (carrier == SurfaceCarrierProfile.HtmlCss)
            return ResolveHtml(typeKey, slot, family, carrier);

        if (family is null)
            return Unsupported(typeKey, slot, carrier, "family-unregistered:" + typeKey);

        if (family.Strategy == SurfaceStrategy.Unsupported)
            return Unsupported(typeKey, slot, carrier, "family-unsupported:" + typeKey);

        var effectiveSlot = slot.Length == 0 ? family.MaterialSlot : slot;
        if (!IsKnownSlot(effectiveSlot))
            return Unsupported(typeKey, effectiveSlot, carrier, "slot-unregistered:" + effectiveSlot);

        var isPropertyFamily = family.Strategy == SurfaceStrategy.PropertyFace;
        if (carrier == SurfaceCarrierProfile.WinFormsProperty && !isPropertyFamily)
            return Unsupported(typeKey, effectiveSlot, carrier, "carrier-cannot-property:" + typeKey);

        var material = carrier == SurfaceCarrierProfile.WinFormsProperty
            ? SurfaceMaterialCatalog.FamilyProperty(effectiveSlot)
            : SurfaceMaterialCatalog.FamilyDraw(effectiveSlot);

        var materialId = material?.MaterialId;
        if (string.IsNullOrWhiteSpace(materialId))
            materialId = DefaultMaterialFor(effectiveSlot);
        if (string.IsNullOrWhiteSpace(materialId))
            return Unsupported(typeKey, effectiveSlot, carrier, "material-unresolved:" + effectiveSlot);

        var native = carrier == SurfaceCarrierProfile.WinFormsDraw
            ? (family.Strategy is SurfaceStrategy.OwnerDrawContainer or SurfaceStrategy.CustomPaint
                ? SurfaceNativeFacePolicy.OwnerDraw
                : SurfaceNativeFacePolicy.Property)
            : (NativeFlatInputTypes.Contains(typeKey)
                ? SurfaceNativeFacePolicy.NativeFlat
                : SurfaceNativeFacePolicy.Property);

        return new SurfaceControlFace(
            typeKey,
            effectiveSlot,
            carrier,
            SurfaceControlFaceState.Material,
            materialId,
            ForegroundTokenFor(typeKey),
            native,
            string.Empty);
    }

    /// <summary>字符串载体 id 重载（载体注册表拼写 → 解析档）。</summary>
    /// <param name="controlType">控件/部件类型键。</param>
    /// <param name="surfaceSlot">材质槽。</param>
    /// <param name="carrierId">载体 id（html/html_page/winforms_owner_draw/winforms_property/...）。</param>
    public static SurfaceControlFace Resolve(string controlType, string? surfaceSlot, string carrierId)
    {
        var id = (carrierId ?? string.Empty).Trim().ToLowerInvariant();
        switch (id)
        {
            case "winforms_property":
            case "winforms_property_face":
            case "property":
                return Resolve(controlType, surfaceSlot, SurfaceCarrierProfile.WinFormsProperty);
            case "winforms_owner_draw":
            case "winforms_draw":
            case "owner_draw":
            case "winforms":
            case "draw":
                return Resolve(controlType, surfaceSlot, SurfaceCarrierProfile.WinFormsDraw);
            case "html":
            case "html_page":
            case "html_css":
            case "css":
                return Resolve(controlType, surfaceSlot, SurfaceCarrierProfile.HtmlCss);
            default:
                return Unsupported(
                    (controlType ?? string.Empty).Trim().ToLowerInvariant(),
                    (surfaceSlot ?? string.Empty).Trim(),
                    SurfaceCarrierProfile.WinFormsDraw,
                    "carrier-unregistered:" + id);
        }
    }

    /// <summary>列出全部控件族 × 载体档的表（门禁/覆盖率扫描的唯一枚举）。</summary>
    public static IReadOnlyList<SurfaceControlFace> All()
    {
        var faces = new List<SurfaceControlFace>();
        var profiles = new[]
        {
            SurfaceCarrierProfile.WinFormsDraw,
            SurfaceCarrierProfile.WinFormsProperty,
            SurfaceCarrierProfile.HtmlCss,
        };

        foreach (var family in SurfaceControlFamilyRegistry.Families.OrderBy(f => f.TypeKey, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var profile in profiles)
                faces.Add(Resolve(family.TypeKey, family.MaterialSlot, profile));
        }

        foreach (var profile in profiles)
        {
            faces.Add(Resolve("htmlviewer", "page_fill", profile));
            faces.Add(Resolve("html_page", "page_fill", profile));
        }

        return faces;
    }

    private static SurfaceControlFace ResolveHtml(
        string typeKey,
        string slot,
        SurfaceControlFamilySpec? family,
        SurfaceCarrierProfile carrier)
    {
        var isPage = typeKey is "htmlviewer" or "webview2" or "html" or "html_page" or "page" or "document" or "view_root";
        var effectiveSlot = slot.Length == 0
            ? (isPage ? "page_fill" : family?.MaterialSlot ?? string.Empty)
            : slot;
        if (effectiveSlot.Length == 0)
            return Unsupported(typeKey, effectiveSlot, carrier, "slot-undeclared:");
        if (!IsKnownSlot(effectiveSlot))
            return Unsupported(typeKey, effectiveSlot, carrier, "slot-unregistered:" + effectiveSlot);

        if (!isPage && family is not null && family.Strategy == SurfaceStrategy.Unsupported)
            return Unsupported(typeKey, effectiveSlot, carrier, "family-unsupported:" + typeKey);

        if (!isPage && family is null && effectiveSlot is not ("page_fill" or "control_face" or "control_surface" or "panel_surface" or "flat"))
            return Unsupported(typeKey, effectiveSlot, carrier, "family-unregistered:" + typeKey);

        var material = effectiveSlot == "page_fill"
            ? "page_fill"
            : SurfaceMaterialCatalog.FamilyDraw(effectiveSlot)?.MaterialId;
        if (string.IsNullOrWhiteSpace(material))
            material = DefaultMaterialFor(effectiveSlot);
        if (string.IsNullOrWhiteSpace(material))
            return Unsupported(typeKey, effectiveSlot, carrier, "material-unresolved:" + effectiveSlot);

        return new SurfaceControlFace(
            typeKey,
            effectiveSlot,
            carrier,
            SurfaceControlFaceState.Material,
            material,
            isPage ? "text_primary" : ForegroundTokenFor(typeKey),
            SurfaceNativeFacePolicy.None,
            string.Empty);
    }

    private static SurfaceControlFace Unsupported(
        string controlType, string slot, SurfaceCarrierProfile carrier, string reason)
        => new(
            controlType,
            slot,
            carrier,
            SurfaceControlFaceState.ExplicitUnsupported,
            string.Empty,
            string.Empty,
            SurfaceNativeFacePolicy.None,
            reason);

    private static string ForegroundTokenFor(string typeKey)
        => typeKey switch
        {
            "groupbox" => "text_muted",
            _ => "text_primary",
        };

    private static readonly HashSet<string> NativeFlatInputTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "textbox", "richtextbox", "maskedtextbox", "listview", "listbox", "combobox", "treeview",
    };

    private static readonly HashSet<string> KnownSlots = new(StringComparer.Ordinal)
    {
        SurfaceSlotNames.PanelSurface,
        SurfaceSlotNames.ControlFace,
        SurfaceSlotNames.ControlSurface,
        SurfaceSlotNames.HostSurface,
        SurfaceSlotNames.NestedSurface,
        SurfaceSlotNames.LeafSurface,
        SurfaceSlotNames.RowSurface,
        SurfaceSlotNames.SidebarSurface,
        SurfaceSlotNames.ComposerSurface,
        SurfaceSlotNames.StreamSurface,
        SurfaceSlotNames.RegionSurface,
        SurfaceSlotNames.BubbleSurface,
        SurfaceSlotNames.BubbleStroke,
        SurfaceSlotNames.PanelStroke,
        SurfaceSlotNames.OverlaySurface,
        SurfaceSlotNames.RowHover,
        "page_fill",
        "control_face_quiet",
        "panel_card_quiet",
        "flat",
    };

    /// <summary>槽是否在声明词表内。</summary>
    /// <param name="slot">槽名。</param>
    public static bool IsKnownSlot(string? slot)
        => slot is { Length: > 0 } && KnownSlots.Contains(slot);

    private static string DefaultMaterialFor(string slot)
        => slot switch
        {
            SurfaceSlotNames.PanelSurface => "panel_card_ref",
            SurfaceSlotNames.ControlFace => "control_face_ref",
            SurfaceSlotNames.ControlSurface => "control_glass",
            SurfaceSlotNames.HostSurface => "panel_shell_ref",
            SurfaceSlotNames.NestedSurface => "nested_surface",
            SurfaceSlotNames.LeafSurface => "leaf_surface",
            SurfaceSlotNames.RowSurface => "panel_sunken_ref",
            SurfaceSlotNames.SidebarSurface => "panel_face_ref",
            SurfaceSlotNames.ComposerSurface => "panel_face_ref",
            SurfaceSlotNames.StreamSurface => "panel_shell_ref",
            SurfaceSlotNames.RegionSurface => "panel_region_ref",
            SurfaceSlotNames.BubbleSurface => "bubble_glass",
            SurfaceSlotNames.BubbleStroke => "page_plane",
            SurfaceSlotNames.PanelStroke => "page_plane",
            SurfaceSlotNames.OverlaySurface => "panel_metal",
            SurfaceSlotNames.RowHover => "panel_sunken_ref",
            "page_fill" => "page_fill",
            "control_face_quiet" => "control_face_quiet",
            "panel_card_quiet" => "panel_card_quiet",
            "flat" => "flat",
            _ => string.Empty,
        };
}

/// <summary>
/// 载体契约门面（C4 入口）：把跨载体控件面解析挂到既有 <see cref="SurfaceCarrierContract"/> 语义上。
/// </summary>
public static class SurfaceCarrierContract
{
    /// <summary>解析控件角色 × 载体能力的显式面。</summary>
    public static SurfaceControlFace ResolveFace(
        string controlType, string? surfaceSlot, SurfaceCarrierProfile carrier)
        => SurfaceControlFace.Resolve(controlType, surfaceSlot, carrier);

    /// <summary>字符串载体 id 重载。</summary>
    public static SurfaceControlFace ResolveFace(string controlType, string? surfaceSlot, string carrierId)
        => SurfaceControlFace.Resolve(controlType, surfaceSlot, carrierId);

    /// <summary>完整跨载体解析表。</summary>
    public static IReadOnlyList<SurfaceControlFace> Faces()
        => SurfaceControlFace.All();
}

/// <summary>一次对比度取样（面底色 × 前景令牌）。</summary>
public sealed record SurfaceContrastSample(
    string Subject,
    string ForegroundToken,
    string BackgroundToken,
    int ForegroundArgb,
    int BackgroundArgb,
    double Ratio,
    bool Passed);

/// <summary>对比度门报告（全部取样必须达标）。</summary>
public sealed record SurfaceContrastReport(IReadOnlyList<SurfaceContrastSample> Samples, double MinimumRatio)
{
    /// <summary>是否全部取样达标。</summary>
    public bool Passed => Samples.Count > 0 && Samples.All(s => s.Passed);

    /// <summary>未达标取样。</summary>
    public IReadOnlyList<SurfaceContrastSample> Failures
        => Samples.Where(s => !s.Passed).ToList();
}

/// <summary>
/// 对比度门（C4）：纳入 WinForms 叶控件（按解析面材质底色）与 HTML 页底（<c>page_fill</c>）。
/// <para>算术单源 = <see cref="SurfaceForegroundPolicy"/>；本类只负责取样、叠色与阈值判定。</para>
/// </summary>
public static class SurfaceContrastGate
{
    /// <summary>最小对比度（WCAG AA 正文）。</summary>
    public const double MinimumRatio = SurfaceForegroundPolicy.MinimumContrastRatio;

    /// <summary>检查单个前景/背景对。</summary>
    public static SurfaceContrastSample Compare(
        string subject, string foregroundToken, string backgroundToken, int foregroundArgb, int backgroundArgb)
    {
        var ratio = SurfaceForegroundPolicy.ContrastRatio(foregroundArgb, backgroundArgb);
        return new SurfaceContrastSample(
            subject, foregroundToken, backgroundToken, foregroundArgb, backgroundArgb, ratio, ratio >= MinimumRatio);
    }

    /// <summary>
    /// 按声明令牌与材质目录求值全部面（WinForms 叶控件 + HTML 页底）。
    /// <para>令牌表键 = 令牌 id，值 = hex/rgb 色串；材质取 <see cref="SurfaceMaterialCatalog"/> 当前发布，
    /// 未发布时按材质 id 的声明令牌代表色合成，保证门禁可离线运行。</para>
    /// </summary>
    /// <param name="tokens">令牌 id → 色串。</param>
    /// <param name="materials">材质 id → 已解析材质（可空，空 ⇒ 读目录）。</param>
    /// <param name="pageToken">页底色令牌 id。</param>
    public static SurfaceContrastReport Evaluate(
        IReadOnlyDictionary<string, string> tokens,
        IReadOnlyDictionary<string, ResolvedMaterial>? materials = null,
        string pageToken = "page_fill")
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var colors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in tokens)
        {
            if (SurfaceColorParser.TryParseArgb(pair.Value, out var argb))
                colors[pair.Key] = argb;
        }

        if (!colors.TryGetValue(pageToken, out var pageArgb))
            pageArgb = unchecked((int)0xFFD9D9D9);

        var resolvedMaterials = materials ?? CollectCatalogMaterials();
        var samples = new List<SurfaceContrastSample>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var face in SurfaceControlFace.All())
        {
            if (!face.IsMaterial || face.ForegroundToken.Length == 0) continue;
            var subject = face.ControlType + "|" + face.SurfaceSlot + "|" + face.Carrier;
            if (!seen.Add(subject)) continue;

            var backgroundColor = BackgroundOf(face.Material, resolvedMaterials, colors, pageArgb, out var backgroundToken);
            if (!colors.TryGetValue(face.ForegroundToken, out var foregroundArgb))
                continue;

            samples.Add(Compare(subject, face.ForegroundToken, backgroundToken, foregroundArgb, backgroundColor));
        }

        // HTML 页底（两类正文令牌都必须达标，避免只有主文本过门而次级文字掉出）。
        foreach (var fgToken in new[] { "text_primary", "text_muted" })
        {
            if (!colors.TryGetValue(fgToken, out var fgArgb)) continue;
            samples.Add(Compare("html_page|page_fill|HtmlCss", fgToken, pageToken, fgArgb, pageArgb));
        }

        return new SurfaceContrastReport(samples, MinimumRatio);
    }

    private static int BackgroundOf(
        string materialId,
        IReadOnlyDictionary<string, ResolvedMaterial> materials,
        IReadOnlyDictionary<string, int> colors,
        int pageArgb,
        out string token)
    {
        if (materials.TryGetValue(materialId, out var material))
        {
            var layers = SurfaceMaterialFace.FillLayersOf(material);
            if (UiMaterialFillPolicy.TrySelectFill(layers, out var selected))
            {
                token = materialId;
                return SurfaceColorComposition.Over((int)selected, pageArgb);
            }
        }

        var fallbackToken = TokenForMaterial(materialId);
        if (colors.TryGetValue(fallbackToken, out var baseArgb))
        {
            token = fallbackToken;
            return SurfaceColorComposition.Over(baseArgb, pageArgb);
        }

        token = "page_fill";
        return pageArgb;
    }

    private static string TokenForMaterial(string materialId)
        => materialId switch
        {
            "control_face" or "control_face_ref" or "control_face_quiet" => "face_fill",
            "panel_card_ref" or "panel_card_quiet" => "card_fill",
            "panel_sunken_ref" or "muted_surface" => "sunken_fill",
            "flat" => "flat_fill",
            "control_glass" => "glass_fill",
            "page_fill" or "page_plane" => "page_fill",
            _ => materialId,
        };

    private static IReadOnlyDictionary<string, ResolvedMaterial> CollectCatalogMaterials()
    {
        var result = new Dictionary<string, ResolvedMaterial>(StringComparer.OrdinalIgnoreCase);
        void Add(ResolvedMaterial? material)
        {
            if (material is not null && material.MaterialId.Length > 0)
                result[material.MaterialId] = material;
        }

        var current = SurfaceMaterialCatalog.Current;
        if (current.Global is { } global) Add(global);
        if (current.GlobalProperty is { } globalProperty) Add(globalProperty);
        foreach (var slot in KnownSlotsForCatalog())
        {
            Add(SurfaceMaterialCatalog.FamilyDraw(slot));
            Add(SurfaceMaterialCatalog.FamilyProperty(slot));
        }

        foreach (var pair in current.Containers ?? new Dictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>())
        {
            foreach (var material in pair.Value.Values) Add(material);
        }

        foreach (var pair in current.PropertyContainers ?? new Dictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>())
        {
            foreach (var material in pair.Value.Values) Add(material);
        }

        return result;
    }

    private static IEnumerable<string> KnownSlotsForCatalog()
        => new[]
        {
            SurfaceSlotNames.PanelSurface, SurfaceSlotNames.ControlFace, SurfaceSlotNames.ControlSurface,
            SurfaceSlotNames.HostSurface, SurfaceSlotNames.NestedSurface, SurfaceSlotNames.LeafSurface,
            SurfaceSlotNames.RowSurface, SurfaceSlotNames.SidebarSurface, SurfaceSlotNames.ComposerSurface,
            SurfaceSlotNames.StreamSurface, SurfaceSlotNames.RegionSurface, SurfaceSlotNames.BubbleSurface,
            SurfaceSlotNames.BubbleStroke, SurfaceSlotNames.PanelStroke, SurfaceSlotNames.OverlaySurface,
            SurfaceSlotNames.RowHover, "control_face_quiet", "panel_card_quiet", "flat",
        };
}

/// <summary>表面覆盖率门（C4）：声明树中每个可绘制控件必须有显式面，或带原因的显式不支持。</summary>
public static class SurfaceCoverageGate
{
    /// <summary>检查一组解析面：材质面必须有非空材质与前景令牌；不支持必须有原因。</summary>
    /// <param name="faces">待检面（null ⇒ 全表）。</param>
    public static IReadOnlyList<string> Violations(IEnumerable<SurfaceControlFace>? faces = null)
    {
        var list = (faces ?? SurfaceControlFace.All()).ToList();
        var violations = new List<string>();
        foreach (var face in list)
        {
            if (face.IsMaterial)
            {
                if (face.Material.Length == 0)
                    violations.Add(face.ControlType + "|" + face.Carrier + ":empty-material");
                if (face.ForegroundToken.Length == 0)
                    violations.Add(face.ControlType + "|" + face.Carrier + ":missing-foreground-token");
                continue;
            }

            if (face.State != SurfaceControlFaceState.ExplicitUnsupported)
                violations.Add(face.ControlType + "|" + face.Carrier + ":invalid-state");
            else if (face.Reason.Length == 0)
                violations.Add(face.ControlType + "|" + face.Carrier + ":unsupported-without-reason");
        }

        return violations;
    }

    /// <summary>未登记原因号（用于运行时日志/门禁断言）：<c>SkinDecorator_unsupported=0</c> 口径。</summary>
    public static IReadOnlyList<SurfaceControlFace> UnsupportedDrawableFaces(IEnumerable<SurfaceControlFace>? faces = null)
        => (faces ?? SurfaceControlFace.All())
            .Where(f => f.IsUnsupported && f.Reason.StartsWith("family-unsupported:", StringComparison.Ordinal))
            .ToList();
}
