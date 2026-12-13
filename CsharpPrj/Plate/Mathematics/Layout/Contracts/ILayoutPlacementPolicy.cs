using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout;

/// <summary>
/// 布局放置策略抽象：足印规划、边界裁决、占用/间距/支撑判定全部由策略实现。
/// <para>纯算法层契约：策略不引用引擎实体、不读写编辑存储；输入输出均为中性布局类型。</para>
/// </summary>
public interface ILayoutPlacementPolicy
{
    /// <summary>把候选站点规划为足印；非法输入由实现显式抛错。</summary>
    LayoutFootprint PlanFootprint(LayoutSite site, LayoutGridSpec grid, LayoutConstraints constraints);

    /// <summary>足印是否完整落在矩阵边界内。</summary>
    bool IsInBounds(LayoutFootprint footprint, LayoutGridSpec grid);

    /// <summary>占用裁决：实体冲突 + 已布局站点重叠；返回原因与冲突格诊断。</summary>
    PlacementRejectionReason CheckOccupancy(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        out IReadOnlyList<string> tags);

    /// <summary>间距裁决：候选与已接受足印之间是否满足最小间距。</summary>
    bool SatisfiesSpacing(
        LayoutFootprint candidate,
        IReadOnlyList<LayoutFootprint> accepted,
        LayoutConstraints constraints,
        LayoutGridSpec grid,
        out IReadOnlyList<string> tags);

    /// <summary>支撑/落地裁决：返回原因、支撑顶面格 Y 与诊断标签。</summary>
    PlacementRejectionReason CheckLanding(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        LayoutConstraints constraints,
        LayoutGridSpec grid,
        out int supportTopY,
        out IReadOnlyList<string> tags);
}
