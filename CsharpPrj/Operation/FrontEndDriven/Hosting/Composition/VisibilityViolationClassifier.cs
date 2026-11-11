namespace FrontEndDriven.Pipeline;

/// <summary>
/// 可见性违规根因分类：结构类 = 重渲染永不可修（config-error）；瞬态类 = 布局/时序尚未就位，可经重渲染自愈。
/// </summary>
internal enum VisibilityViolationKind
{
    /// <summary>瞬态类：父链合法且几何上可容纳 ⇒ 布局/时序未就位，可自愈。</summary>
    Transient = 0,

    /// <summary>结构类·父链非法：物理孤立（Parent == null）或 TabPage 父链无 TabControl 宿主。</summary>
    ParentChain = 1,

    /// <summary>结构类·几何永久越界：控件自身尺寸超过宿主客户区，任何坐标下都无法完整落入宿主。</summary>
    ExtentExceedsHost = 2
}

/// <summary>
/// 可见性契约的结构类判定（纯判据，无 WinForms 依赖，可单测）。
/// <para>
/// 判据只使用「不随重渲染改变」的事实：
/// 1) 父链非法 —— 物理孤立 / TabPage 无 TabControl 宿主，重渲染不会重建父链；
/// 2) 几何永久越界 —— 控件自身宽或高超过宿主客户区。该判据只比尺寸、不做坐标换算，
///    因此与坐标系缺陷解耦：无论 Left/Top 取何值，超尺寸控件都不可能完整落入宿主，
///    而重渲染只会复现同一声明尺寸。
/// </para>
/// <para>
/// 其余情况（如零尺寸尚未 realize、位置暂未就位、宿主客户区尚未成形）归为瞬态，
/// 交由既有自愈机制处理，避免把可自愈瞬态误判成结构性。
/// </para>
/// </summary>
internal static class VisibilityViolationClassifier
{
    /// <summary>按事实判定根因；仅在「应可见却不可见」时调用。</summary>
    public static VisibilityViolationKind Classify(
        bool hasParent,
        bool isTabPage,
        bool tabPageHasTabControlHost,
        int controlWidth,
        int controlHeight,
        int hostClientWidth,
        int hostClientHeight)
    {
        if (!hasParent)
            return VisibilityViolationKind.ParentChain;

        if (isTabPage && !tabPageHasTabControlHost)
            return VisibilityViolationKind.ParentChain;

        // 几何性永久越界：只比尺寸（宿主客户区也是尺寸，不做坐标换算）。
        // 零尺寸/宿主未成形属瞬态，不在此列。
        if (controlWidth > 0
            && controlHeight > 0
            && hostClientWidth > 0
            && hostClientHeight > 0
            && (controlWidth > hostClientWidth || controlHeight > hostClientHeight))
        {
            return VisibilityViolationKind.ExtentExceedsHost;
        }

        return VisibilityViolationKind.Transient;
    }

    /// <summary>结构类 = 重渲染永不可修，应计入 structuralViolated 并升 Error。</summary>
    public static bool IsStructural(VisibilityViolationKind kind)
        => kind != VisibilityViolationKind.Transient;
}
