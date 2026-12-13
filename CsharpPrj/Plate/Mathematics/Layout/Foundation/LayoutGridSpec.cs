using System;

namespace MathematicalAlgorithms.Layout;

/// <summary>
/// 布局矩阵格规格：原点、格宽、世界边界与连续坐标 ↔ 格索引的唯一换算口径。
/// <para>本类型只做中性空间换算，不引用引擎实体、材质、渲染或玩法规则。</para>
/// </summary>
public readonly record struct LayoutGridSpec(
    double OriginXCm,
    double OriginYCm,
    double OriginZCm,
    double CellCm,
    int MinX,
    int MinY,
    int MinZ,
    int MaxX,
    int MaxY,
    int MaxZ)
{
    /// <summary>格宽必须为正；边界必须闭合；原点与格宽必须有限。</summary>
    public LayoutGridSpec Validate()
    {
        if (!(CellCm > 0) || double.IsNaN(CellCm))
            throw new ArgumentOutOfRangeException(nameof(CellCm), CellCm, "布局格宽必须为正");

        if (!double.IsFinite(OriginXCm) || !double.IsFinite(OriginYCm) || !double.IsFinite(OriginZCm))
            throw new ArgumentOutOfRangeException(nameof(OriginXCm), "格原点必须是有限值");

        if (MinX > MaxX || MinY > MaxY || MinZ > MaxZ)
            throw new ArgumentException("布局边界必须满足 Min <= Max", nameof(MinX));

        return this;
    }

    /// <summary>连续 cm 坐标 → 格索引（数学 floor，负坐标不向零截断）。</summary>
    public int ToCellX(double xCm) => FloorDiv(xCm - OriginXCm);

    /// <inheritdoc cref="ToCellX(double)"/>
    public int ToCellY(double yCm) => FloorDiv(yCm - OriginYCm);

    /// <inheritdoc cref="ToCellX(double)"/>
    public int ToCellZ(double zCm) => FloorDiv(zCm - OriginZCm);

    /// <summary>连续坐标三元组换算为格索引。</summary>
    public (int X, int Y, int Z) ToCell(double xCm, double yCm, double zCm) =>
        (ToCellX(xCm), ToCellY(yCm), ToCellZ(zCm));

    /// <summary>格索引 → 格心（cm）。</summary>
    public double CenterX(int cellX) => OriginXCm + (cellX + 0.5) * CellCm;

    /// <inheritdoc cref="CenterX(int)"/>
    public double CenterY(int cellY) => OriginYCm + (cellY + 0.5) * CellCm;

    /// <inheritdoc cref="CenterX(int)"/>
    public double CenterZ(int cellZ) => OriginZCm + (cellZ + 0.5) * CellCm;

    /// <summary>格索引是否在声明边界内。</summary>
    public bool Contains(int x, int y, int z) =>
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY &&
        z >= MinZ && z <= MaxZ;

    /// <summary>连续坐标是否落在边界对应的半开区间内。</summary>
    public bool Contains(double xCm, double yCm, double zCm) =>
        Contains(ToCellX(xCm), ToCellY(yCm), ToCellZ(zCm));

    private int FloorDiv(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            throw new ArgumentOutOfRangeException(nameof(value), "待格化坐标必须是有限值");

        double cell = Math.Floor(value / CellCm);
        if (cell <= int.MinValue) return int.MinValue;
        if (cell >= int.MaxValue) return int.MaxValue;
        return (int)cell;
    }
}
