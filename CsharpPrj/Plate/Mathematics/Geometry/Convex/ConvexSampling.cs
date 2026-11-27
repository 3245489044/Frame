namespace MathematicalAlgorithms.Geometry;

/// <summary>体素写出回调：格索引为世界格（相对 <c>gridOriginCm</c> 的整数格）。</summary>
public delegate void ConvexCellWriter(int ix, int iy, int iz, byte material, double coverage);

/// <summary>
/// 凸体采样与体素化：材质覆盖、轻量体积守恒、体素回退路径共用。
/// <para>覆盖率为 2×2×2 固定采样点（0.25/0.75 偏移），同一输入逐值可复现。</para>
/// </summary>
public static class ConvexSampling
{
    /// <summary>单格覆盖率 ∈ [0,1]。</summary>
    public static double Coverage(Convex convex, in Vec3d cellMin, double cellSize)
    {
        if (!(cellSize > 0)) throw new ArgumentOutOfRangeException(nameof(cellSize), cellSize, "格边长必须为正");

        int inside = 0;
        const double quarter = 0.25;
        const double threeQuarter = 0.75;
        Span<double> offsets = stackalloc double[2] { quarter, threeQuarter };

        for (int z = 0; z < 2; z++)
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 2; x++)
        {
            var sample = new Vec3d(
                cellMin.X + offsets[x] * cellSize,
                cellMin.Y + offsets[y] * cellSize,
                cellMin.Z + offsets[z] * cellSize);
            if (convex.Contains(sample)) inside++;
        }

        return inside / 8.0;
    }

    /// <summary>
    /// 体素化到世界格：<paramref name="conservative"/> = 只要覆盖率 &gt; 0 就写（保守），否则覆盖率 ≥ 0.5 才写。
    /// 返回写出的格数。
    /// </summary>
    public static int Voxelize(
        Convex convex,
        double cellSizeCm,
        in Vec3d gridOriginCm,
        int sizeX,
        int sizeY,
        int sizeZ,
        byte material,
        bool conservative,
        ConvexCellWriter? writer)
    {
        if (!(cellSizeCm > 0)) throw new ArgumentOutOfRangeException(nameof(cellSizeCm), cellSizeCm, "格边长必须为正");
        if (convex.IsDegenerate) return 0;

        var bounds = convex.Bounds;
        double gridMaxX = gridOriginCm.X + sizeX * cellSizeCm;
        double gridMaxY = gridOriginCm.Y + sizeY * cellSizeCm;
        double gridMaxZ = gridOriginCm.Z + sizeZ * cellSizeCm;
        if (bounds.Max.X <= gridOriginCm.X || bounds.Min.X >= gridMaxX ||
            bounds.Max.Y <= gridOriginCm.Y || bounds.Min.Y >= gridMaxY ||
            bounds.Max.Z <= gridOriginCm.Z || bounds.Min.Z >= gridMaxZ)
        {
            return 0;
        }

        int ix0 = Clamp((int)Math.Floor((bounds.Min.X - gridOriginCm.X) / cellSizeCm), 0, sizeX - 1);
        int iy0 = Clamp((int)Math.Floor((bounds.Min.Y - gridOriginCm.Y) / cellSizeCm), 0, sizeY - 1);
        int iz0 = Clamp((int)Math.Floor((bounds.Min.Z - gridOriginCm.Z) / cellSizeCm), 0, sizeZ - 1);
        int ix1 = Clamp((int)Math.Floor((bounds.Max.X - gridOriginCm.X) / cellSizeCm), 0, sizeX - 1);
        int iy1 = Clamp((int)Math.Floor((bounds.Max.Y - gridOriginCm.Y) / cellSizeCm), 0, sizeY - 1);
        int iz1 = Clamp((int)Math.Floor((bounds.Max.Z - gridOriginCm.Z) / cellSizeCm), 0, sizeZ - 1);

        double threshold = conservative ? 0.0 : 0.5;
        int written = 0;

        for (int iz = iz0; iz <= iz1; iz++)
        for (int iy = iy0; iy <= iy1; iy++)
        for (int ix = ix0; ix <= ix1; ix++)
        {
            var cellMin = new Vec3d(
                gridOriginCm.X + ix * cellSizeCm,
                gridOriginCm.Y + iy * cellSizeCm,
                gridOriginCm.Z + iz * cellSizeCm);

            double coverage = Coverage(convex, cellMin, cellSizeCm);
            if (coverage <= threshold) continue;

            writer?.Invoke(ix, iy, iz, material, coverage);
            written++;
        }

        return written;
    }

    private static int Clamp(int value, int lo, int hi) => value < lo ? lo : value > hi ? hi : value;
}
