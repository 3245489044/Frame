using System;
using MathematicalAlgorithms.Fields;

namespace MathematicalAlgorithms.Integration;

/// <summary>
/// 质量审计：积分质量、边界通量、输运残差、相对误差。
/// <para>每次爆炸/每帧输运后调用；误差超过阈值由调用方记事件/显式失败，而不是「看起来差不多」。</para>
/// <para><c>fluxAudit</c> 槽位契约：槽 0 = 净边界流出（正号，累加）；槽 1 = 本次输运总质量残差
/// <c>before - after - 本次流出</c>（覆盖写）。<see cref="BoundaryFlux"/> 只读槽 0，
/// <see cref="Residual"/> 只读槽 1，两者不相加，避免双重计数。</para>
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

    /// <summary>
    /// 边界通量（只读槽 0，流出为正）。槽 0 缺失或非有限返回 0。
    /// <para>不得对全部槽求和：槽 1 是残差，不是通量。</para>
    /// </summary>
    public static double BoundaryFlux(ReadOnlySpan<double> fluxAudit)
    {
        if (fluxAudit.Length == 0) return 0.0;
        double flux = fluxAudit[0];
        return double.IsFinite(flux) ? flux : 0.0;
    }

    /// <summary>
    /// 本次输运的总质量残差（只读槽 1）：<c>before - after - 本次流出</c>。
    /// <para>数组不足两槽返回 0；槽 1 非有限时原样返回，便于调用方显式失败而不是静默归零。</para>
    /// </summary>
    public static double Residual(ReadOnlySpan<double> fluxAudit)
        => fluxAudit.Length < 2 ? 0.0 : fluxAudit[1];

    /// <summary>相对误差：<c>|before - after - flux| / max(1, |before|)</c>。</summary>
    public static double RelativeError(double before, double after, double flux)
    {
        double scale = Math.Max(1.0, Math.Abs(before));
        return Math.Abs(before - after - flux) / scale;
    }
}
