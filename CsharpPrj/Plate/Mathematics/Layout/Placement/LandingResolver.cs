using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout.Placement;

/// <summary>
/// 支撑/落地裁决：在足印底面附近向下扫描实体列，检查是否存在稳定支撑。
/// <para>不模拟重力轨迹；只回答足印底面是否有支撑、支撑高度是否高于底面。</para>
/// </summary>
public static class LandingResolver
{
    /// <summary>
    /// 检查足印支撑。返回裁决原因、支撑顶面高度（格 Y）与探针标签；格宽由布局格规格注入。
    /// </summary>
    public static PlacementRejectionReason Resolve(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        LayoutConstraints constraints,
        LayoutGridSpec grid,
        out int supportTopY,
        out IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(probe);
        constraints.Validate();
        grid.Validate();

        supportTopY = 0;
        var found = new List<string>();
        bool hasSupport = false;

        int startY = footprint.MinY;
        int stopY = footprint.MinY - (int)Math.Ceiling(constraints.SupportDepthCm / grid.CellCm);

        for (int z = footprint.MinZ; z <= footprint.MaxZ; z++)
        for (int x = footprint.MinX; x <= footprint.MaxX; x++)
        {
            int? top = probe.ColumnSupportTop(x, z, startY, stopY) ?? probe.ColumnTop(x, z, startY, stopY);
            if (top is null)
            {
                found.Add($"no-support@({x},{z})");
                continue;
            }

            hasSupport = true;
            supportTopY = Math.Max(supportTopY, top.Value);
            found.Add($"support@({x},{top.Value},{z})");
        }

        tags = found;

        if (!hasSupport)
            return PlacementRejectionReason.NoSupport;

        // 支撑顶面高于足印底面，说明底面会穿进支撑体。
        if (supportTopY > footprint.MinY)
            return PlacementRejectionReason.StartBlocked;

        return PlacementRejectionReason.None;
    }
}
