using System;
using MathematicalAlgorithms.Fields;

namespace MathematicalAlgorithms.Integration;

/// <summary>
/// 求积：格心采样与子格积分。
/// <para>粗格→细格只做插值；细格→粗格必须做体积积分，否则质量随分辨率漂移。</para>
/// </summary>
public static class Quadrature
{
    /// <summary>格心值乘以格体积（单格积分）。</summary>
    public static double CellIntegral(double centerValue, in Grid3 grid) => centerValue * grid.CellVolume;

    /// <summary>把细网格值按体积平均降采样到粗网格（守恒：粗格值 = 细格质量 / 粗格体积）。</summary>
    public static void DownsampleAverage(
        ReadOnlySpan<double> fine, in Grid3 fineGrid,
        Span<double> coarse, in Grid3 coarseGrid,
        int ratio)
    {
        if (ratio <= 0) throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "降采样比必须为正");
        int coarseTotal = coarseGrid.Total;
        if (coarse.Length < coarseTotal) throw new ArgumentException("coarse 容量不足", nameof(coarse));
        if (fine.Length < fineGrid.Total) throw new ArgumentException("fine 容量不足", nameof(fine));

        double scale = 1.0 / (ratio * ratio * ratio);
        for (int cz = 0; cz < coarseGrid.Nz; cz++)
        for (int cy = 0; cy < coarseGrid.Ny; cy++)
        for (int cx = 0; cx < coarseGrid.Nx; cx++)
        {
            double sum = 0;
            int samples = 0;
            for (int dz = 0; dz < ratio; dz++)
            for (int dy = 0; dy < ratio; dy++)
            for (int dx = 0; dx < ratio; dx++)
            {
                int fx = cx * ratio + dx;
                int fy = cy * ratio + dy;
                int fz = cz * ratio + dz;
                if (!fineGrid.InBounds(fx, fy, fz)) continue;
                sum += fine[fineGrid.Index(fx, fy, fz)];
                samples++;
            }

            coarse[coarseGrid.Index(cx, cy, cz)] = samples > 0 ? sum * scale : 0;
        }
    }

    /// <summary>粗格值的体积积分（×ratio³ 还原到细格量纲）。</summary>
    public static double IntegrateUpsampled(ReadOnlySpan<double> coarse, in Grid3 coarseGrid, int ratio) =>
        MassAudit.Integral(coarse, in coarseGrid) * ratio * ratio * ratio;
}
