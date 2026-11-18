#nullable enable

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 材质槽名的**唯一拼写源**：族表、装配器与回退选择都从这里取值。
/// <para>为什么需要：槽名一旦以字面量散落在装配器里（<c>"control_face"</c>/<c>"host_surface"</c>/<c>"row_surface"</c>），
/// 改声明就会漏改某一处，表现为「声明了却永远取不到」。</para>
/// </summary>
public static class SurfaceSlotNames
{
    /// <summary>卡片/面板背景槽（容器派生槽的落点）。</summary>
    public const string PanelSurface = "panel_surface";

    /// <summary>内容控件面槽（属性通道：TextBox/ListView 等）。</summary>
    public const string ControlFace = "control_face";

    /// <summary>可玻璃叶子面槽（仅 true owner-draw 叶子：Button/CheckBox 等）。</summary>
    public const string ControlSurface = "control_surface";

    /// <summary>结构宿主槽（SplitContainer/SplitterPanel；各档映射 flat）。</summary>
    public const string HostSurface = "host_surface";

    /// <summary>嵌套容器槽（不铺底色/不画边/不投影 ⇒ 不产面）。</summary>
    public const string NestedSurface = "nested_surface";

    /// <summary>叶子/行槽（只保留凹陷底或继承父面）。</summary>
    public const string LeafSurface = "leaf_surface";

    /// <summary>行/兜底实心槽（属性通道全局回退）。</summary>
    public const string RowSurface = "row_surface";

    /// <summary>结构槽：侧栏容器（区域主容器）。</summary>
    public const string SidebarSurface = "sidebar_surface";

    /// <summary>结构槽：输入区容器（区域主容器）。</summary>
    public const string ComposerSurface = "composer_surface";

    /// <summary>结构槽：流式内容容器（区域主容器）。</summary>
    public const string StreamSurface = "stream_surface";

    /// <summary>结构槽：通用区域容器（区域主容器）。</summary>
    public const string RegionSurface = "region_surface";

    /// <summary>叶子槽：气泡面（与宿主同会话，无独立承接位）。</summary>
    public const string BubbleSurface = "bubble_surface";

    /// <summary>叶子槽：气泡描边（stroke-only，无面）。</summary>
    public const string BubbleStroke = "bubble_stroke";

    /// <summary>叶子槽：面板描边（stroke-only，无面）。</summary>
    public const string PanelStroke = "panel_stroke";

    /// <summary>叶子槽：覆盖层（采样宿主自身）。</summary>
    public const string OverlaySurface = "overlay_surface";

    /// <summary>叶子槽：行 hover 态（与行共用绘制面）。</summary>
    public const string RowHover = "row_hover";
}
