using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout.Placement;

/// <summary>
/// 间距裁决：按足印包围盒与已接受站点计算 X/Z 方向最小间距。
/// <para>当前为轴对齐包围盒口径；旋转建筑的精确多边形间距由后续凸足印扩展。</para>
/// </summary>
public static class SpacingResolver
{
    /// <summary>检查候选足印是否满足与所有已接受站点的最小间距；格宽由布局格规格注入。</summary>
    public static bool SatisfiesSpacing(
        LayoutFootprint candidate,
        IReadOnlyList<LayoutFootprint> accepted,
        LayoutConstraints constraints,
        LayoutGridSpec grid,
        out IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        constraints.Validate();
        grid.Validate();

        var violations = new List<string>();
        double minXCells = Math.Max(0, constraints.MinSpacingXCm / grid.CellCm);
        double minZCells = Math.Max(0, constraints.MinSpacingZCm / grid.CellCm);

        foreach (var existing in accepted)
        {
            double gapX = HorizontalGap(candidate.MinX, candidate.MaxX, existing.MinX, existing.MaxX);
            double gapZ = HorizontalGap(candidate.MinZ, candidate.MaxZ, existing.MinZ, existing.MaxZ);

            if (gapX < minXCells || gapZ < minZCells)
            {
                violations.Add(
                    $"spacing::{existing.SiteId} gapX={gapX:0.##} gapZ={gapZ:0.##}");
            }
        }

        tags = violations;
        return violations.Count == 0;
    }

    /// <summary>两轴对齐区间在水平方向的格间距；重叠时返回 0。</summary>
    private static double HorizontalGap(int aMin, int aMax, int bMin, int bMax)
    {
        if (aMax < bMin) return bMin - aMax - 1;
        if (bMax < aMin) return aMin - bMax - 1;
        return 0;
    }
}
