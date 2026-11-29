namespace MathematicalAlgorithms.Fields;

/// <summary>
/// 规则三维格（长度单位 cm）。格心约定：<c>center = origin + (i + 0.5) * step</c>；
/// 定义域为半开区间 <c>[origin, origin + N * step)</c>。
/// <para>索引唯一口径：<c>index = (iz * Ny + iy) * Nx + ix</c>（x 最快）。调用方不得自行 <c>floor</c>
/// 或写 <c>×16 / ÷16</c>——粗格与细格都是本类型的一个实例。</para>
/// <para><see langword="default"/> 是结构性非法值（步长 0、维数 0），构造必须走校验构造函数。</para>
/// </summary>
public readonly struct Grid3 : IEquatable<Grid3>
{
    /// <summary>格原点 X（cm）。</summary>
    public readonly double OriginX;

    /// <summary>格原点 Y（cm）。</summary>
    public readonly double OriginY;

    /// <summary>格原点 Z（cm）。</summary>
    public readonly double OriginZ;

    /// <summary>格步长（cm），三轴同值。</summary>
    public readonly double StepCm;

    /// <summary>X 向格数。</summary>
    public readonly int Nx;

    /// <summary>Y 向格数。</summary>
    public readonly int Ny;

    /// <summary>Z 向格数。</summary>
    public readonly int Nz;

    public Grid3(double originX, double originY, double originZ, double stepCm, int nx, int ny, int nz)
    {
        if (!double.IsFinite(originX) || !double.IsFinite(originY) || !double.IsFinite(originZ))
            throw new ArgumentOutOfRangeException(nameof(originX), originX, "格原点必须是有限值");
        if (!(stepCm > 0) || !double.IsFinite(stepCm))
            throw new ArgumentOutOfRangeException(nameof(stepCm), stepCm, "格步长必须是有限正数");
        if (nx <= 0)
            throw new ArgumentOutOfRangeException(nameof(nx), nx, "Nx 必须 > 0");
        if (ny <= 0)
            throw new ArgumentOutOfRangeException(nameof(ny), ny, "Ny 必须 > 0");
        if (nz <= 0)
            throw new ArgumentOutOfRangeException(nameof(nz), nz, "Nz 必须 > 0");

        long total = (long)nx * ny * nz;
        if (total > int.MaxValue)
            throw new ArgumentException($"格总数 {total} 超过 int 上限，请拆分网格", nameof(nx));

        OriginX = originX;
        OriginY = originY;
        OriginZ = originZ;
        StepCm = stepCm;
        Nx = nx;
        Ny = ny;
        Nz = nz;
    }

    /// <summary>格总数。</summary>
    public int Total => Nx * Ny * Nz;

    /// <summary>单元格体积（cm³）。</summary>
    public double CellVolume => StepCm * StepCm * StepCm;

    /// <summary>定义域下界 X（cm，含）。</summary>
    public double MinX => OriginX;

    /// <summary>定义域下界 Y（cm，含）。</summary>
    public double MinY => OriginY;

    /// <summary>定义域下界 Z（cm，含）。</summary>
    public double MinZ => OriginZ;

    /// <summary>定义域上界 X（cm，不含）。</summary>
    public double MaxX => OriginX + Nx * StepCm;

    /// <summary>定义域上界 Y（cm，不含）。</summary>
    public double MaxY => OriginY + Ny * StepCm;

    /// <summary>定义域上界 Z（cm，不含）。</summary>
    public double MaxZ => OriginZ + Nz * StepCm;

    /// <summary>第 <paramref name="ix"/> 个 X 格心（cm）。</summary>
    public double CenterX(int ix) => OriginX + (ix + 0.5) * StepCm;

    /// <summary>第 <paramref name="iy"/> 个 Y 格心（cm）。</summary>
    public double CenterY(int iy) => OriginY + (iy + 0.5) * StepCm;

    /// <summary>第 <paramref name="iz"/> 个 Z 格心（cm）。</summary>
    public double CenterZ(int iz) => OriginZ + (iz + 0.5) * StepCm;

    /// <summary>
    /// 单轴坐标 → 格索引（<c>floor((value - axisOrigin) / step)</c>）。
    /// <para>不夹取：越界索引原样返回，由调用方决定 <c>Clamp</c> 或拒绝。</para>
    /// </summary>
    public int AxisToCell(double value, double axisOrigin)
    {
        double cell = Math.Floor((value - axisOrigin) / StepCm);
        if (cell <= int.MinValue)
            return int.MinValue;
        if (cell >= int.MaxValue)
            return int.MaxValue;
        return (int)cell;
    }

    /// <summary>索引换算（带越界检查，非热路径）。</summary>
    public int Index(int ix, int iy, int iz)
    {
        if (!InBounds(ix, iy, iz))
            throw new ArgumentOutOfRangeException(nameof(ix), ix, $"格索引越界：({ix},{iy},{iz}) 不在 [{Nx}×{Ny}×{Nz}] 内");
        return (iz * Ny + iy) * Nx + ix;
    }

    /// <summary>索引反解（带越界检查）。</summary>
    public void Decode(int index, out int ix, out int iy, out int iz)
    {
        if ((uint)index >= (uint)Total)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"索引必须在 [0,{Total}) 内");

        int plane = Nx * Ny;
        iz = index / plane;
        int remainder = index - iz * plane;
        iy = remainder / Nx;
        ix = remainder - iy * Nx;
    }

    /// <summary>格索引是否在界内（半开区间口径）。</summary>
    public bool InBounds(int ix, int iy, int iz)
        => (uint)ix < (uint)Nx && (uint)iy < (uint)Ny && (uint)iz < (uint)Nz;

    /// <summary>坐标是否落在定义域半开区间内。</summary>
    public bool Contains(double x, double y, double z)
        => x >= OriginX && x < MaxX && y >= OriginY && y < MaxY && z >= OriginZ && z < MaxZ;

    public bool Equals(Grid3 other)
        => OriginX == other.OriginX && OriginY == other.OriginY && OriginZ == other.OriginZ
           && StepCm == other.StepCm && Nx == other.Nx && Ny == other.Ny && Nz == other.Nz;

    public override bool Equals(object? obj) => obj is Grid3 other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(OriginX, OriginY, OriginZ, StepCm, Nx, Ny, Nz);

    public static bool operator ==(in Grid3 left, in Grid3 right) => left.Equals(right);

    public static bool operator !=(in Grid3 left, in Grid3 right) => !left.Equals(right);

    public override string ToString()
        => $"Grid3(origin=({OriginX},{OriginY},{OriginZ}), step={StepCm}, n={Nx}×{Ny}×{Nz})";
}
