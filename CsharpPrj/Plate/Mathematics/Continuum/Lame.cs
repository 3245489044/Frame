namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 线弹性拉梅换算的唯一落点（单位：长度 cm、质量 kg、力 kgf）。
/// <para><c>λ = Eν / ((1+ν)(1-2ν))</c>，<c>μ = E / (2(1+ν))</c>，
/// <c>cp = √((λ+2μ)/ρ)</c>，<c>cs = √(μ/ρ)</c>。</para>
/// <para>密度显式给出，调用方不得再自己乘除单位；无密度重载按 ρ = 1 归一化，
/// 只用于「同单位制内的相对速度」，不要当成真实波速。</para>
/// </summary>
public static class Lame
{
    /// <summary>单位密度（ρ = 1）归一化：<c>cp = √(λ+2μ)</c>，<c>cs = √μ</c>。</summary>
    public static void FromYoungPoisson(
        double e, double nu,
        out double lambda, out double mu, out double cp, out double cs)
        => FromYoungPoisson(e, nu, 1.0, out lambda, out mu, out cp, out cs);

    /// <summary>
    /// 由杨氏模量、泊松比与密度换算拉梅常数与纵/横波速。
    /// </summary>
    /// <param name="e">杨氏模量 E（与力的单位一致），必须为有限正数。</param>
    /// <param name="nu">泊松比 ν，必须落在 (-1, 0.5)（0.5 为不可压缩极限）。</param>
    /// <param name="density">密度 ρ（kg/cm³），必须为有限正数。</param>
    public static void FromYoungPoisson(
        double e, double nu, double density,
        out double lambda, out double mu, out double cp, out double cs)
    {
        if (!(e > 0.0) || !double.IsFinite(e))
            throw new ArgumentOutOfRangeException(nameof(e), e, "杨氏模量必须是有限正数");
        if (!(nu > -1.0 && nu < 0.5))
            throw new ArgumentOutOfRangeException(nameof(nu), nu, "泊松比必须落在 (-1, 0.5)");
        if (!(density > 0.0) || !double.IsFinite(density))
            throw new ArgumentOutOfRangeException(nameof(density), density, "密度必须是有限正数");

        double denominator = (1.0 + nu) * (1.0 - 2.0 * nu);
        lambda = e * nu / denominator;
        mu = e / (2.0 * (1.0 + nu));
        cp = Math.Sqrt((lambda + 2.0 * mu) / density);
        cs = Math.Sqrt(mu / density);
    }
}
