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

    /// <summary>行/兜底实心槽（属性通道全局回退）。</summary>
    public const string RowSurface = "row_surface";
}
