using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout;

/// <summary>建筑足印覆盖格（局部格坐标，不含世界原点换算）。</summary>
public readonly record struct LayoutFootprintCell(int X, int Y, int Z, LayoutPart Part);

/// <summary>建筑部件类型：用于裁决优先级和后续几何生成，不绑定具体材质。</summary>
public enum LayoutPart
{
    /// <summary>未指定部件。</summary>
    Unknown = 0,

    /// <summary>基座/地基。</summary>
    Plinth = 1,

    /// <summary>墙体。</summary>
    Wall = 2,

    /// <summary>楼板/层间结构。</summary>
    Floor = 3,

    /// <summary>屋顶。</summary>
    Roof = 4,

    /// <summary>装饰或附属构件。</summary>
    Decor = 5,
}

/// <summary>建筑足印：格包围盒、旋转角、优先级与覆盖格集合。</summary>
public sealed record LayoutFootprint
{
    public LayoutFootprint(
        string siteId,
        int minX,
        int minY,
        int minZ,
        int sizeX,
        int sizeY,
        int sizeZ,
        double rotationYaw,
        int priority,
        IReadOnlyList<LayoutFootprintCell> cells)
    {
        SiteId = siteId ?? throw new ArgumentNullException(nameof(siteId));
        MinX = minX;
        MinY = minY;
        MinZ = minZ;
        SizeX = sizeX;
        SizeY = sizeY;
        SizeZ = sizeZ;
        RotationYaw = rotationYaw;
        Priority = priority;
        Cells = cells ?? throw new ArgumentNullException(nameof(cells));

        if (SizeX <= 0 || SizeY <= 0 || SizeZ <= 0)
            throw new ArgumentOutOfRangeException(nameof(sizeX), "足印三轴格数必须为正");
        if (double.IsNaN(rotationYaw) || double.IsInfinity(rotationYaw))
            throw new ArgumentOutOfRangeException(nameof(rotationYaw), "旋转角必须是有限值");
    }

    /// <summary>所属站点 ID。</summary>
    public string SiteId { get; }

    public int MinX { get; }
    public int MinY { get; }
    public int MinZ { get; }
    public int SizeX { get; }
    public int SizeY { get; }
    public int SizeZ { get; }

    /// <summary>Yaw 旋转角（rad）；轴对齐建筑可为 0。</summary>
    public double RotationYaw { get; }

    /// <summary>裁决优先级：数值越大越优先。</summary>
    public int Priority { get; }

    /// <summary>覆盖格（只读）。</summary>
    public IReadOnlyList<LayoutFootprintCell> Cells { get; }

    public int MaxX => MinX + SizeX - 1;
    public int MaxY => MinY + SizeY - 1;
    public int MaxZ => MinZ + SizeZ - 1;

    public long CellCount => (long)SizeX * SizeY * SizeZ;

    public bool Contains(int x, int y, int z) =>
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY &&
        z >= MinZ && z <= MaxZ;

    public bool Intersects(in LayoutFootprint other) =>
        MinX <= other.MaxX && MaxX >= other.MinX &&
        MinY <= other.MaxY && MaxY >= other.MinY &&
        MinZ <= other.MaxZ && MaxZ >= other.MinZ;

    /// <summary>按 x 最快、y 次之、z 最慢的局部扁平索引；越界返回 -1。</summary>
    public int LocalIndex(int x, int y, int z)
    {
        if (!Contains(x, y, z)) return -1;
        return (z - MinZ) * SizeX * SizeY + (y - MinY) * SizeX + (x - MinX);
    }

    /// <summary>遍历足印内全部格；部件取默认值，调用方可按位置细分。</summary>
    public IEnumerable<LayoutFootprintCell> EnumerateCells(LayoutPart fallbackPart = LayoutPart.Unknown)
    {
        for (int z = MinZ; z <= MaxZ; z++)
        for (int y = MinY; y <= MaxY; y++)
        for (int x = MinX; x <= MaxX; x++)
            yield return new LayoutFootprintCell(x, y, z, fallbackPart);
    }
}
