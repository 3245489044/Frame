namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 体素盒并集的质量属性：体积（cm³）、质心（cm）、惯性张量（cm²·kg）、质量（kg）。
/// <para>密度口径与 Core 的 <c>kg/cm³</c> 对齐；凸体解析质量仍走 <see cref="ConvexMass"/>。</para>
/// </summary>
public static class InertiaTensor
{
    /// <summary>
    /// 按盒并集累加质量/质心/惯性：盒质量 <c>m = ρ·V</c>，惯性为盒局部对角项 + 平行轴。
    /// <paramref name="originCm"/> 为格 (0,0,0) 的格心坐标。
    /// </summary>
    public static Mass Compute(ReadOnlySpan<VoxelBlock> blocks, double cellSizeCm,
                               double densityKgPerCm3, in Vec3d originCm)
    {
        double volume = 0;
        double totalMass = 0;
        var comAcc = Vec3d.Zero;

        double cxx = 0, cyy = 0, czz = 0, cxy = 0, cyz = 0, czx = 0;

        for (int i = 0; i < blocks.Length; i++)
        {
            var block = blocks[i];
            double sx = (block.X1 - block.X0 + 1) * cellSizeCm;
            double sy = (block.Y1 - block.Y0 + 1) * cellSizeCm;
            double sz = (block.Z1 - block.Z0 + 1) * cellSizeCm;
            if (sx <= 0 || sy <= 0 || sz <= 0) continue;

            double cellVolume = sx * sy * sz;
            double mass = densityKgPerCm3 * cellVolume;
            if (!(mass > 0)) continue;

            var center = new Vec3d(
                originCm.X + (block.X0 + block.X1) * 0.5 * cellSizeCm,
                originCm.Y + (block.Y0 + block.Y1) * 0.5 * cellSizeCm,
                originCm.Z + (block.Z0 + block.Z1) * 0.5 * cellSizeCm);

            volume += cellVolume;
            totalMass += mass;
            comAcc += center * mass;

            double localX = mass / 12.0 * (sy * sy + sz * sz);
            double localY = mass / 12.0 * (sx * sx + sz * sz);
            double localZ = mass / 12.0 * (sx * sx + sy * sy);

            double cx = center.X, cy = center.Y, cz = center.Z;
            cxx += localX + mass * (cy * cy + cz * cz);
            cyy += localY + mass * (cx * cx + cz * cz);
            czz += localZ + mass * (cx * cx + cy * cy);
            cxy += -mass * cx * cy;
            cyz += -mass * cy * cz;
            czx += -mass * cz * cx;
        }

        if (!(totalMass > 0)) return new Mass(0, Vec3d.Zero, Mat3d.Zero, 0);

        var com = comAcc / totalMass;

        // 从原点移到质心（平行轴反向）。
        double mx = com.X, my = com.Y, mz = com.Z;
        cxx -= totalMass * (my * my + mz * mz);
        cyy -= totalMass * (mx * mx + mz * mz);
        czz -= totalMass * (mx * mx + my * my);
        cxy -= -totalMass * mx * my;
        cyz -= -totalMass * my * mz;
        czx -= -totalMass * mz * mx;

        return new Mass(volume, com, new Mat3d(cxx, cyy, czz, cxy, cyz, czx), totalMass);
    }
}
