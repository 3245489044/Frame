#nullable enable

using System;
using System.Collections.Generic;
using Modules.CapabilityResolution;

namespace Share.Conversation.Rendering.Surface;

// 控件族策略的唯一身份已迁入 Ui.Vocabulary（UiControlStrategy）；
// 本项目经 VocabularyAliases.cs 做编译期名称绑定（不定义第二类型）。

/// <summary>边缘归属。</summary>
public enum SurfaceEdgeMode { Material, FrameHost, Native }

/// <summary>光探针归属（后续批次使用；本批保留声明）。</summary>
public enum SurfaceProbeMode { PerControl, PerHost }

/// <summary>平台 chrome 策略（A1）。</summary>
public enum SurfaceChromePolicy { Native, Replace, Unsupported }

/// <summary>回落策略：玻璃族必须 ≥ L2；非玻璃族允许 L5。</summary>
public enum SurfaceFallbackPolicy { RequireGlassFace, AllowSolid, NonGlass }

/// <summary>旧样式色在表面体系中的角色（C 类）。</summary>
public enum SurfaceStyleRole { AccentTint, NeutralHint, DirectColor, Ignore }

/// <summary>内容绘制归属（后续批次使用）。</summary>
public enum SurfaceContentKind { None, Text, Items, Glyph }

/// <summary>
/// 控件族声明（单一登记点）：策略、材质槽、背板/边缘/光归属、chrome 策略、回落策略与最低档。
/// </summary>
public sealed record SurfaceControlFamilySpec(
    string TypeKey,
    SurfaceStrategy Strategy,
    string MaterialSlot,
    bool OwnsBackColor,
    SurfaceEdgeMode EdgeMode,
    SurfaceProbeMode ProbeMode,
    SurfaceChromePolicy ChromePolicy,
    SurfaceFallbackPolicy FallbackPolicy,
    SurfaceStyleRole StyleRole,
    SurfaceContentKind Content,
    SurfaceFallbackStep MinimumStep)
{
    /// <summary>
    /// 组件契约 id（两载体共用；缺省 = 类型键）。
    /// <para>目的：原生族与 <c>ui_part_*</c> 落在同一 id 空间，改一个令牌两载体同时生效。</para>
    /// </summary>
    public string ComponentId { get; init; } = TypeKey;

    /// <summary>
    /// 属性面能否兑现透明背景（WinForms <c>SupportsTransparentBackColor</c> 的单一能力声明）。
    /// <para>投影器只读本标志决定是否保留 alpha；反射启用/校验只是兑现手段，不构成第二套能力判断。</para>
    /// </summary>
    public bool SupportsTransparentBackColor { get; init; }
}

/// <summary>
/// 控件族注册表（取代“白名单 + SplitterPanel 过滤”的自造限制）。
/// <para>未登记 ⇒ 沿用旧白名单（零回归）；登记后按族分派。</para>
/// </summary>
public static class SurfaceControlFamilyRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, SurfaceControlFamilySpec> ByType = new(StringComparer.OrdinalIgnoreCase);
    private static bool _defaultsLoaded;

    /// <summary>登记/覆盖一个族（测试与负对照也走这里）。</summary>
    public static void Register(SurfaceControlFamilySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        EnsureDefaults();
        lock (Gate) ByType[spec.TypeKey] = spec;
    }

    /// <summary>按类型键取族（未登记 ⇒ null）。</summary>
    public static SurfaceControlFamilySpec? For(string? typeKey)
    {
        if (typeKey is not { Length: > 0 }) return null;
        EnsureDefaults();
        lock (Gate) return ByType.TryGetValue(typeKey, out var spec) ? spec : null;
    }


    /// <summary>全部登记（诊断/门禁扫描）。</summary>
    public static IReadOnlyCollection<SurfaceControlFamilySpec> Families
    {
        get
        {
            EnsureDefaults();
            lock (Gate) return ByType.Values;
        }
    }

    /// <summary>载入默认族（幂等；Install 前也由 <see cref="For"/> 兜底触发）。</summary>
    public static void EnsureDefaults()
    {
        if (_defaultsLoaded) return;
        lock (Gate)
        {
            if (_defaultsLoaded) return;
            RegisterCore();
            _defaultsLoaded = true;
        }
    }

    private static void RegisterCore()
    {
        foreach (var key in new[] { "panel", "flowlayoutpanel", "tablelayoutpanel", "usercontrol" })
        {
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.OwnerDrawContainer, SurfaceSlotNames.PanelSurface, true,
                SurfaceEdgeMode.Material, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Native, SurfaceFallbackPolicy.RequireGlassFace,
                SurfaceStyleRole.Ignore, SurfaceContentKind.Text, SurfaceFallbackStep.L2SolidFace)
            {
                // Panel 族（含派生容器）在 WinForms 支持透明背景；UserControl 不在此列。
                SupportsTransparentBackColor = key != "usercontrol",
            };
        }

        // 自绘文字/内容的容器（GroupBox 画标题、Label 画文本）：通道归属必须与族声明一致。
        // 旧实现由另一张「自绘内容 ⇒ 属性通道」名单把它们从 OwnerDrawContainer 抢走，
        // 造成族声明的 MaterialSlot/EdgeMode 全部失效（禁再由名单判通道，见 Card UiChannelPolicy）。
        foreach (var key in new[] { "groupbox", "label" })
        {
            // C4：文字类叶控件必须落到属性面控件槽（control_face 族面），
            // 不得继承结构卡槽 panel_surface（其材质面向合成面，属性通道解析得到无面/错面）。
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.PropertyFace, SurfaceSlotNames.ControlFace, true,
                SurfaceEdgeMode.Material, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Native, SurfaceFallbackPolicy.RequireGlassFace,
                SurfaceStyleRole.Ignore, SurfaceContentKind.Text, SurfaceFallbackStep.L2SolidFace)
            {
                SupportsTransparentBackColor = true,
            };
        }

        foreach (var key in new[] { "textbox", "richtextbox", "maskedtextbox", "listview", "listbox", "combobox", "treeview" })
        {
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.PropertyFace, SurfaceSlotNames.ControlFace, true,
                SurfaceEdgeMode.Material, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Native, SurfaceFallbackPolicy.RequireGlassFace,
                SurfaceStyleRole.NeutralHint, SurfaceContentKind.Text, SurfaceFallbackStep.L2SolidFace);
        }

        foreach (var key in new[] { "button", "checkbox" })
        {
            // C1：自绘外壳族（只画背景/边框，内容仍由原生控件绘制；不接管编辑区/弹出列表）。
            // 真玻璃叶子：像素面 = 帧计划的 card face（背景图由宿主贴到控件，原生文字仍由控件绘制）。
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.CustomPaint, SurfaceSlotNames.ControlSurface, true,
                SurfaceEdgeMode.Material, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Native, SurfaceFallbackPolicy.RequireGlassFace,
                SurfaceStyleRole.AccentTint, SurfaceContentKind.Glyph, SurfaceFallbackStep.L2SolidFace);
        }

        foreach (var key in new[] { "splitcontainer", "splitterpanel" })
        {
            ByType[key] = new SurfaceControlFamilySpec(
                // 结构宿主（不是卡片）：host_surface 在各档都映射 flat（页面声明底色），
                // 避免 SplitContainer 面板被画成 panel_frost 而把整窗铺平成同一块玻璃面（panelToPage → 1.0）。
                // 边缘由 SurfaceFrameHost 补：host_surface 各档都映射 flat（无 stroke），
                // 若仍声明 Material，宿主改平后会连 1px 玻璃边一起丢掉（borderToPanel 归零）。
                key, SurfaceStrategy.OwnerDrawContainer, SurfaceSlotNames.HostSurface, true,
                SurfaceEdgeMode.FrameHost, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Native, SurfaceFallbackPolicy.RequireGlassFace,
                SurfaceStyleRole.Ignore, SurfaceContentKind.None, SurfaceFallbackStep.L2SolidFace);
        }

        foreach (var key in new[]
                 {
                     "statusstrip", "toolstrip", "menustrip", "contextmenustrip",
                     "progressbar", "trackbar", "numericupdown", "datetimepicker",
                 })
        {
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.Unsupported, SurfaceSlotNames.RowSurface, false,
                SurfaceEdgeMode.Native, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Unsupported, SurfaceFallbackPolicy.NonGlass,
                SurfaceStyleRole.DirectColor, SurfaceContentKind.None, SurfaceFallbackStep.L5Unsupported);
        }

        // A1：平台 NC chrome 登记为 Native/Unsupported，只做可见化，不承诺玻璃。
        foreach (var key in new[] { "listview-header", "scrollbar", "scrollbar-corner", "combobox-popup", "splitter", "titlebar" })
        {
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.Unsupported, SurfaceSlotNames.RowSurface, false,
                SurfaceEdgeMode.Native, SurfaceProbeMode.PerControl,
                SurfaceChromePolicy.Native, SurfaceFallbackPolicy.NonGlass,
                SurfaceStyleRole.DirectColor, SurfaceContentKind.None, SurfaceFallbackStep.L5Unsupported);
        }

        // 载体能力事实（B 链）：窗口化 WebView2 无合成器、WM_PRINT 不可采样 ⇒ 显式登记为 Unsupported。
        // 禁再由「GetType().Name.ToLowerInvariant()」的隐式键把未知载体当普通节点（分析 11.17 E13/X10）。
        foreach (var key in new[] { "htmlviewer", "webview2", "unsupported" })
        {
            ByType[key] = new SurfaceControlFamilySpec(
                key, SurfaceStrategy.Unsupported, SurfaceSlotNames.RowSurface, false,
                SurfaceEdgeMode.Native, SurfaceProbeMode.PerHost,
                SurfaceChromePolicy.Unsupported, SurfaceFallbackPolicy.NonGlass,
                SurfaceStyleRole.DirectColor, SurfaceContentKind.None, SurfaceFallbackStep.L5Unsupported);
        }
    }

}
