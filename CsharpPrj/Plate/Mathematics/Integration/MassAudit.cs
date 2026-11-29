using System;
using MathematicalAlgorithms.Fields;

namespace MathematicalAlgorithms.Integration;

/// <summary>
/// 质量审计：积分质量、边界通量、相对误差。
/// <para>每次爆炸/每帧输运后调用；误差超过阈值由调用方记事件/显式失败，而不是「看起来差不多」。</para>
/// </summary>
public static class MassAudit
{
    /// <summary>积分质量：<c>Σ rho · cellVolume</c>（rho 为质量密度 kg/cm³，结果 kg）。</summary>
    public static double Integral(ReadOnlySpan<double> rho, in Grid3 grid)
    {
        int total = grid.Total;
        if (rho.Length < total) throw new ArgumentException("rho 容量不足", nameof(rho));

        double sum = 0;
        for (int i = 0; i < total; i++) sum += rho[i];
        return sum * grid.CellVolume;
    }

    /// <summary>边界通量合计（流出为正）。</summary>
    public static double BoundaryFlux(ReadOnlySpan<double> fluxAudit)
    {
        double sum = 0;
        for (int i = 0; i < fluxAudit.Length; i++)
        {
            double v = fluxAudit[i];
            if (double.IsFinite(v)) sum += v;
        }

        return sum;
    }

    /// <summary>相对误差：<c>|before - after - flux| / max(1, |before|)</c>。</summary>
    public static double RelativeError(double before, double after, double flux)
    {
        double scale = Math.Max(1.0, Math.Abs(before));
        return Math.Abs(before - after - flux) / scale;
    }
}
