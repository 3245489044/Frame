using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout.Placement;

/// <summary>
/// 候选足印规划：把站点连续足印换算为格包围盒，按约束收缩余量并生成覆盖格。
/// <para>纯几何规划，不读取世界实体，不裁决占用。</para>
/// </summary>
public static class FootprintPlanner
{
    /// <summary>按格宽和站点足印生成足印；越界由调用方结合 <see cref="LayoutGridSpec"/> 判断。</summary>
    public static LayoutFootprint Plan(LayoutSite site, LayoutGridSpec grid, LayoutConstraints constraints)
    {
        site.Validate();
        grid.Validate();
        constraints.Validate();

        double halfX = site.FootprintXCm * 0.5 + constraints.FootprintMarginCm;
        double halfZ = site.FootprintZCm * 0.5 + constraints.FootprintMarginCm;

        double minXCm = site.CenterXCm - halfX;
        double maxXCm = site.CenterXCm + halfX;
        double minZCm = site.CenterZCm - halfZ;
        double maxZCm = site.CenterZCm + halfZ;

        int minX = grid.ToCellX(minXCm);
        int maxX = grid.ToCellX(maxXCm);
        int minZ = grid.ToCellZ(minZCm);
        int maxZ = grid.ToCellZ(maxZCm);

        int baseY = grid.ToCellY(site.CenterYCm);
        int topY = grid.ToCellY(site.CenterYCm + site.HeightCm);
        int minY = Math.Min(baseY, topY);
        int maxY = Math.Max(baseY, topY);

        int sizeX = Math.Max(1, maxX - minX + 1);
        int sizeY = Math.Max(1, maxY - minY + 1);
        int sizeZ = Math.Max(1, maxZ - minZ + 1);

        var cells = EnumerateRotatedCells(
            site, grid, constraints,
            minX, minY, minZ, sizeX, sizeY, sizeZ);

        var footprint = new LayoutFootprint(
            site.SiteId,
            minX, minY, minZ,
            sizeX, sizeY, sizeZ,
            site.RotationYaw,
            PriorityOf(site.TypeId),
            cells);

        return footprint;
    }

    /// <summary>
    /// 枚举足印覆盖格。当前先给出保守 AABB 覆盖；yaw ≠ 0 时把矩形四个角转回站点局部坐标，
    /// 只保留落在未旋转矩形内的格，避免旋转足印把整片方形空地都算成占用。
    /// </summary>
    private static IReadOnlyList<LayoutFootprintCell> EnumerateRotatedCells(
        LayoutSite site,
        LayoutGridSpec grid,
        LayoutConstraints constraints,
        int minX,
        int minY,
        int minZ,
        int sizeX,
        int sizeY,
        int sizeZ)
    {
        bool axisAligned = Math.Abs(site.RotationYaw) < 1e-9;
        if (axisAligned) return Array.Empty<LayoutFootprintCell>();

        double halfX = site.FootprintXCm * 0.5 + constraints.FootprintMarginCm;
        double halfZ = site.FootprintZCm * 0.5 + constraints.FootprintMarginCm;
        double cos = Math.Cos(-site.RotationYaw);
        double sin = Math.Sin(-site.RotationYaw);
        var cells = new List<LayoutFootprintCell>(sizeX * sizeY * sizeZ);

        for (int z = minZ; z < minZ + sizeZ; z++)
        for (int y = minY; y < minY + sizeY; y++)
        for (int x = minX; x < minX + sizeX; x++)
        {
            double worldX = grid.CenterX(x);
            double worldZ = grid.CenterZ(z);
            double localX = cos * (worldX - site.CenterXCm) - sin * (worldZ - site.CenterZCm);
            double localZ = sin * (worldX - site.CenterXCm) + cos * (worldZ - site.CenterZCm);

            if (Math.Abs(localX) > halfX + 1e-9 || Math.Abs(localZ) > halfZ + 1e-9) continue;
            cells.Add(new LayoutFootprintCell(x, y, z, LayoutPart.Unknown));
        }

        return cells;
    }

    /// <summary>足印是否完整落在矩阵边界内。</summary>
    public static bool IsInBounds(LayoutFootprint footprint, LayoutGridSpec grid) =>
        grid.Contains(footprint.MinX, footprint.MinY, footprint.MinZ) &&
        grid.Contains(footprint.MaxX, footprint.MaxY, footprint.MaxZ);

    /// <summary>
    /// 部件优先级：地基 > 墙体 > 楼板 > 屋顶 > 装饰。
    /// 当前由类型名做保守映射；后续可由 Engine 注入类型表。
    /// </summary>
    private static int PriorityOf(string typeId)
    {
        var lower = typeId.ToLowerInvariant();

        if (lower.Contains("foundation") || lower.Contains("base") || lower.Contains("plinth")) return 50;
        if (lower.Contains("wall")) return 40;
        if (lower.Contains("floor")) return 30;
        if (lower.Contains("roof")) return 20;
        if (lower.Contains("decor")) return 10;
        return 25;
    }
}
