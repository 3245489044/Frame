namespace MathematicalAlgorithms.Fields;

/// <summary>
/// 越界策略：<see cref="Outside"/> 是枚举默认值，也是采样核的默认行为——越界返回给定哨兵值，
/// 不静默夹取；需要夹取时必须显式传 <see cref="Clamp"/>。
/// </summary>
public enum BoundaryPolicy
{
    /// <summary>越界返回调用方给的 <c>outside</c> 哨兵（默认 +∞）。</summary>
    Outside = 0,

    /// <summary>把查询点夹到最近格心后采样。</summary>
    Clamp = 1,

    /// <summary>越界返回 0（空气口径）。</summary>
    Zero = 2,
}

/// <summary>
/// 采样核的唯一实现：三线性插值、跳过非有限角点的归一插值、中心差分梯度。
/// <para>格心口径与 <see cref="Grid3"/> 一致；插值只在相邻格心之间进行，定义域外的点按
/// <see cref="BoundaryPolicy"/> 处理。禁止在调用方再写一份 <c>floor</c> 或权重。</para>
/// </summary>
public static class FieldSampling
{
    /// <summary>
    /// 三线性插值。定义域为 <c>[origin, origin + N*step)</c>；域外按 <paramref name="policy"/> 处理，
    /// <see cref="BoundaryPolicy.Outside"/> 时返回 <paramref name="outside"/>。
    /// </summary>
    public static double Trilinear(
        ReadOnlySpan<double> values, in Grid3 grid, double x, double y, double z,
        BoundaryPolicy policy = BoundaryPolicy.Outside, double outside = double.PositiveInfinity)
    {
        EnsureLength(values, in grid, nameof(values));
        if (grid.Contains(x, y, z))
            return SampleInside(values, in grid, x, y, z);

        switch (policy)
        {
            case BoundaryPolicy.Clamp:
                return SampleInside(
                    values, in grid,
                    Math.Clamp(x, grid.CenterX(0), grid.CenterX(grid.Nx - 1)),
                    Math.Clamp(y, grid.CenterY(0), grid.CenterY(grid.Ny - 1)),
                    Math.Clamp(z, grid.CenterZ(0), grid.CenterZ(grid.Nz - 1)));
            case BoundaryPolicy.Zero:
                return 0.0;
            default:
                return outside;
        }
    }

    /// <summary>
    /// 跳过非有限角点的三线性插值：只对有限角点加权并归一化权重（与旧支撑势 BFS 口径一致）。
    /// <para>所有角点都非有限时返回 <paramref name="fill"/>。</para>
    /// </summary>
    public static double TrilinearSkipNonFinite(
        ReadOnlySpan<double> values, in Grid3 grid, double x, double y, double z,
        double fill = double.PositiveInfinity)
    {
        EnsureLength(values, in grid, nameof(values));

        double cx = Math.Clamp(x, grid.CenterX(0), grid.CenterX(grid.Nx - 1));
        double cy = Math.Clamp(y, grid.CenterY(0), grid.CenterY(grid.Ny - 1));
        double cz = Math.Clamp(z, grid.CenterZ(0), grid.CenterZ(grid.Nz - 1));

        Locate(cx, grid.OriginX, grid.StepCm, grid.Nx, out int ix0, out int ix1, out double tx);
        Locate(cy, grid.OriginY, grid.StepCm, grid.Ny, out int iy0, out int iy1, out double ty);
        Locate(cz, grid.OriginZ, grid.StepCm, grid.Nz, out int iz0, out int iz1, out double tz);

        int nx = grid.Nx;
        int ny = grid.Ny;
        int z0Row0 = (iz0 * ny + iy0) * nx;
        int z0Row1 = (iz0 * ny + iy1) * nx;
        int z1Row0 = (iz1 * ny + iy0) * nx;
        int z1Row1 = (iz1 * ny + iy1) * nx;

        double sum = 0.0;
        double weightSum = 0.0;
        Accumulate(values[z0Row0 + ix0], (1.0 - tx) * (1.0 - ty) * (1.0 - tz));
        Accumulate(values[z0Row0 + ix1], tx * (1.0 - ty) * (1.0 - tz));
        Accumulate(values[z0Row1 + ix0], (1.0 - tx) * ty * (1.0 - tz));
        Accumulate(values[z0Row1 + ix1], tx * ty * (1.0 - tz));
        Accumulate(values[z1Row0 + ix0], (1.0 - tx) * (1.0 - ty) * tz);
        Accumulate(values[z1Row0 + ix1], tx * (1.0 - ty) * tz);
        Accumulate(values[z1Row1 + ix0], (1.0 - tx) * ty * tz);
        Accumulate(values[z1Row1 + ix1], tx * ty * tz);

        return weightSum <= 1e-9 ? fill : sum / weightSum;

        void Accumulate(double value, double weight)
        {
            if (weight <= 0.0 || !double.IsFinite(value))
                return;
            sum += value * weight;
            weightSum += weight;
        }
    }

    /// <summary>
    /// 中心差分梯度（每 cm），步长取 <see cref="Grid3.StepCm"/>；边界按
    /// <see cref="BoundaryPolicy.Clamp"/> 求值以保证有限差分可算。
    /// </summary>
    public static void Gradient(
        ReadOnlySpan<double> values, in Grid3 grid, double x, double y, double z,
        out double gx, out double gy, out double gz)
    {
        EnsureLength(values, in grid, nameof(values));
        double h = grid.StepCm;
        gx = (Trilinear(values, in grid, x + h, y, z, BoundaryPolicy.Clamp)
              - Trilinear(values, in grid, x - h, y, z, BoundaryPolicy.Clamp)) / (2.0 * h);
        gy = (Trilinear(values, in grid, x, y + h, z, BoundaryPolicy.Clamp)
              - Trilinear(values, in grid, x, y - h, z, BoundaryPolicy.Clamp)) / (2.0 * h);
        gz = (Trilinear(values, in grid, x, y, z + h, BoundaryPolicy.Clamp)
              - Trilinear(values, in grid, x, y, z - h, BoundaryPolicy.Clamp)) / (2.0 * h);
    }

    private static double SampleInside(ReadOnlySpan<double> values, in Grid3 grid, double x, double y, double z)
    {
        Locate(x, grid.OriginX, grid.StepCm, grid.Nx, out int ix0, out int ix1, out double tx);
        Locate(y, grid.OriginY, grid.StepCm, grid.Ny, out int iy0, out int iy1, out double ty);
        Locate(z, grid.OriginZ, grid.StepCm, grid.Nz, out int iz0, out int iz1, out double tz);

        int nx = grid.Nx;
        int ny = grid.Ny;

        int row00 = (iz0 * ny + iy0) * nx;
        int row01 = (iz0 * ny + iy1) * nx;
        int row10 = (iz1 * ny + iy0) * nx;
        int row11 = (iz1 * ny + iy1) * nx;

        double v00 = Lerp(values[row00 + ix0], values[row00 + ix1], tx);
        double v01 = Lerp(values[row01 + ix0], values[row01 + ix1], tx);
        double v10 = Lerp(values[row10 + ix0], values[row10 + ix1], tx);
        double v11 = Lerp(values[row11 + ix0], values[row11 + ix1], tx);

        double v0 = Lerp(v00, v01, ty);
        double v1 = Lerp(v10, v11, ty);

        return Lerp(v0, v1, tz);
    }

    /// <summary>格心索引与权重：<c>f = (v - origin) / step - 0.5</c>，边界夹到边缘格心。</summary>
    private static void Locate(double value, double origin, double step, int n, out int i0, out int i1, out double t)
    {
        double f = (value - origin) / step - 0.5;
        double floor = Math.Floor(f);
        double frac = f - floor;
        int index = (int)floor;

        if (index < 0)
        {
            index = 0;
            frac = 0.0;
        }
        else if (index >= n - 1)
        {
            index = n - 1;
            frac = 0.0;
        }

        i0 = index;
        i1 = index + 1 < n ? index + 1 : n - 1;
        t = frac;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    internal static void EnsureLength(ReadOnlySpan<double> values, in Grid3 grid, string paramName)
    {
        if (values.Length < grid.Total)
            throw new ArgumentException(
                $"{paramName} 长度 {values.Length} 小于格数 {grid.Total}", paramName);
    }
}
