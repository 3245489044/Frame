using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout.Placement;

/// <summary>
/// 占用裁决：检查足印是否命中实体、是否与已接受站点重叠，并回传冲突格诊断。
/// </summary>
public static class OccupancyResolver
{
    /// <summary>检查足印实体冲突；返回首个冲突格与诊断标签。</summary>
    public static bool HasSolidConflict(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        out (int X, int Y, int Z) conflictCell,
        out IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var found = new List<string>();
        conflictCell = default;

        for (int z = footprint.MinZ; z <= footprint.MaxZ; z++)
        for (int y = footprint.MinY; y <= footprint.MaxY; y++)
        for (int x = footprint.MinX; x <= footprint.MaxX; x++)
        {
            if (!probe.IsObstacle(x, y, z) && !probe.IsSolid(x, y, z)) continue;
            conflictCell = (x, y, z);
            found.Add($"obstacle@({x},{y},{z})");
            tags = found;
            return true;
        }

        tags = Array.Empty<string>();
        return false;
    }

    /// <summary>检查足印是否与已接受站点占用重叠。</summary>
    public static bool HasLayoutOverlap(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        out (int X, int Y, int Z) overlapCell,
        out IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var found = new List<string>();
        overlapCell = default;

        for (int z = footprint.MinZ; z <= footprint.MaxZ; z++)
        for (int y = footprint.MinY; y <= footprint.MaxY; y++)
        for (int x = footprint.MinX; x <= footprint.MaxX; x++)
        {
            if (!probe.IsOccupiedByLayout(x, y, z, footprint.SiteId)) continue;
            overlapCell = (x, y, z);
            found.Add($"layout@({x},{y},{z})");
            tags = found;
            return true;
        }

        tags = Array.Empty<string>();
        return false;
    }

    /// <summary>合并实体冲突与布局重叠裁决；任一冲突即拒绝。</summary>
    public static PlacementRejectionReason Resolve(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        out IReadOnlyList<string> tags)
    {
        if (HasSolidConflict(footprint, probe, out _, out var solidTags))
        {
            tags = solidTags;
            return PlacementRejectionReason.SolidConflict;
        }

        if (HasLayoutOverlap(footprint, probe, out _, out var layoutTags))
        {
            tags = layoutTags;
            return PlacementRejectionReason.LayoutOverlap;
        }

        tags = Array.Empty<string>();
        return PlacementRejectionReason.None;
    }
}
