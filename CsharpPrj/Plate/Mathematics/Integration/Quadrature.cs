using System;
using MathematicalAlgorithms.Fields;

namespace MathematicalAlgorithms.Integration;

/// <summary>
/// 求积与分辨率转换。
/// <para>细→粗必须做体积积分（<see cref="Restrict"/>），否则质量随分辨率漂移；
/// 粗→细只做三线性铺展（<see cref="Prolongate"/>），不制造质量。</para>
/// <para>两侧网格不要求整数倍率：按实际几何重叠体积计算，origin/step 各自独立。</para>
/// </summary>
public static class Quadrature
{
    /// <summary>格心值乘以格体积（单格积分，kg）。</summary>
    public static double CellIntegral(double centerValue, in Grid3 grid) => centerValue * grid.CellVolume;

    /// <summary>
    /// 细→粗限制：粗格值 = 细格值在粗格定义域内的体积积分 / 粗格体积（kg/cm³）。
    /// <para>细格与粗格无需整数倍率，按几何重叠体积加权后统一除以粗格体积（体积平均）。</para>
    /// <para>要求细格定义域覆盖粗格定义域（半开区间口径），否则显式抛
    /// <see cref="ArgumentException"/>，不静默外推。</para>
    /// </summary>
    public static void Restrict(
        ReadOnlySpan<double> fine, in Grid3 fineGrid,
        Span<double> coarse, in Grid3 coarseGrid)
    {
        EnsureLength(fine, fineGrid.Total, nameof(fine));
        EnsureLength(coarse, coarseGrid.Total, nameof(coarse));
        EnsureCovers(in fineGrid, in coarseGrid);

        int fineNx = fineGrid.Nx;
        int fineNy = fineGrid.Ny;
        double fineStep = fineGrid.StepCm;
        double fineOriginX = fineGrid.OriginX;
        double fineOriginY = fineGrid.OriginY;
        double fineOriginZ = fineGrid.OriginZ;
        double coarseStep = coarseGrid.StepCm;
        double inverseCoarseVolume = 1.0 / coarseGrid.CellVolume;

        for (int cz = 0; cz < coarseGrid.Nz; cz++)
        {
            double czMin = coarseGrid.OriginZ + cz * coarseStep;
            FineRange(czMin, coarseStep, fineOriginZ, fineStep, fineGrid.Nz, out int fz0, out int fz1);

            for (int cy = 0; cy < coarseGrid.Ny; cy++)
            {
                double cyMin = coarseGrid.OriginY + cy * coarseStep;
                FineRange(cyMin, coarseStep, fineOriginY, fineStep, fineGrid.Ny, out int fy0, out int fy1);

                for (int cx = 0; cx < coarseGrid.Nx; cx++)
                {
                    double cxMin = coarseGrid.OriginX + cx * coarseStep;
                    FineRange(cxMin, coarseStep, fineOriginX, fineStep, fineGrid.Nx, out int fx0, out int fx1);

                    double integral = 0.0;
                    for (int fz = fz0; fz <= fz1; fz++)
                    {
                        double wz = Overlap(czMin, coarseStep, fineOriginZ, fineStep, fz);
                        if (wz <= 0.0) continue;

                        for (int fy = fy0; fy <= fy1; fy++)
                        {
                            double wy = Overlap(cyMin, coarseStep, fineOriginY, fineStep, fy);
                            if (wy <= 0.0) continue;

                            int rowBase = (fz * fineNy + fy) * fineNx;
                            double wyz = wy * wz;

                            for (int fx = fx0; fx <= fx1; fx++)
                            {
                                double wx = Overlap(cxMin, coarseStep, fineOriginX, fineStep, fx);
                                if (wx <= 0.0) continue;

                                integral += fine[rowBase + fx] * (wx * wyz);
                            }
                        }
                    }

                    coarse[coarseGrid.Index(cx, cy, cz)] = integral * inverseCoarseVolume;
                }
            }
        }
    }

    /// <summary>
    /// 粗→细铺展：在每个细格心对粗格做三线性采样（域外按
    /// <see cref="BoundaryPolicy.Clamp"/> 夹到最近格心）。
    /// </summary>
    public static void Prolongate(
        ReadOnlySpan<double> coarse, in Grid3 coarseGrid,
        Span<double> fine, in Grid3 fineGrid)
    {
        EnsureLength(coarse, coarseGrid.Total, nameof(coarse));
        EnsureLength(fine, fineGrid.Total, nameof(fine));

        for (int iz = 0; iz < fineGrid.Nz; iz++)
        {
            double z = fineGrid.CenterZ(iz);
            for (int iy = 0; iy < fineGrid.Ny; iy++)
            {
                double y = fineGrid.CenterY(iy);
                int rowBase = (iz * fineGrid.Ny + iy) * fineGrid.Nx;
                for (int ix = 0; ix < fineGrid.Nx; ix++)
                {
                    fine[rowBase + ix] = FieldSampling.Trilinear(
                        coarse, in coarseGrid, fineGrid.CenterX(ix), y, z, BoundaryPolicy.Clamp);
                }
            }
        }
    }

    /// <summary>
    /// 粗格在该轴上的细格索引范围（含端点）。两端各放宽一格，边界处重叠量为 0，
    /// 从而吸收浮点误差且不漏格。
    /// </summary>
    private static void FineRange(
        double coarseMin, double coarseStep,
        double fineOrigin, double fineStep, int fineCount,
        out int lo, out int hi)
    {
        double coarseMax = coarseMin + coarseStep;
        lo = (int)Math.Floor((coarseMin - fineOrigin) / fineStep) - 1;
        hi = (int)Math.Ceiling((coarseMax - fineOrigin) / fineStep) + 1;

        if (lo < 0) lo = 0;
        if (hi > fineCount - 1) hi = fineCount - 1;
    }

    /// <summary>细格 <paramref name="fineIndex"/> 与粗格区间 <c>[coarseMin, coarseMin+coarseStep]</c> 的重叠长度（cm）。</summary>
    private static double Overlap(
        double coarseMin, double coarseStep,
        double fineOrigin, double fineStep, int fineIndex)
    {
        double fineMin = fineOrigin + fineIndex * fineStep;
        double fineMax = fineMin + fineStep;
        double lo = Math.Max(coarseMin, fineMin);
        double hi = Math.Min(coarseMin + coarseStep, fineMax);
        double length = hi - lo;
        return length > 0.0 ? length : 0.0;
    }

    private static void EnsureCovers(in Grid3 fine, in Grid3 coarse)
    {
        double tol = 1e-9 * Math.Max(1.0, Math.Max(fine.StepCm, coarse.StepCm));
        bool covers = fine.MinX <= coarse.MinX + tol
                      && fine.MinY <= coarse.MinY + tol
                      && fine.MinZ <= coarse.MinZ + tol
                      && fine.MaxX >= coarse.MaxX - tol
                      && fine.MaxY >= coarse.MaxY - tol
                      && fine.MaxZ >= coarse.MaxZ - tol;

        if (!covers)
            throw new ArgumentException(
                "细格定义域必须覆盖粗格定义域（Restrict 只做体积积分，不外推）", nameof(fine));
    }

    private static void EnsureLength(ReadOnlySpan<double> values, int required, string paramName)
    {
        if (values.Length < required)
            throw new ArgumentException(
                $"{paramName} 长度 {values.Length} 小于格数 {required}", paramName);
    }
}
