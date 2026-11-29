namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 应变/应力换算的唯一实现（符号约定：拉为正，压为负）。
/// <para><c>ε = sym(∇u)</c>，<c>σ = λ tr(ε) I + 2μ ε</c>，应变能密度 <c>w = ½ σ:ε</c>。</para>
/// </summary>
public static class StrainStress
{
    /// <summary>由位移梯度 <c>∇u</c> 求小应变张量。</summary>
    /// <param name="gradU">
    /// 9 个分量，行主序：<c>gradU[i*3 + j] = ∂u_i / ∂x_j</c>（i 位移分量，j 空间方向）。
    /// </param>
    public static Tensor3 Strain(ReadOnlySpan<double> gradU)
    {
        if (gradU.Length < 9)
            throw new ArgumentException("gradU 需要 9 个分量（行主序 ∂u_i/∂x_j）", nameof(gradU));

        double e00 = gradU[0];
        double e11 = gradU[4];
        double e22 = gradU[8];
        double e01 = 0.5 * (gradU[1] + gradU[3]);
        double e02 = 0.5 * (gradU[2] + gradU[6]);
        double e12 = 0.5 * (gradU[5] + gradU[7]);
        return new Tensor3(e00, e11, e22, e01, e02, e12);
    }

    /// <summary>由应变求应力（各向同性线弹性）。</summary>
    public static Tensor3 Stress(in Tensor3 eps, double lambda, double mu)
    {
        double bulk = lambda * eps.Trace;
        return new Tensor3(
            bulk + 2.0 * mu * eps.XX,
            bulk + 2.0 * mu * eps.YY,
            bulk + 2.0 * mu * eps.ZZ,
            2.0 * mu * eps.XY,
            2.0 * mu * eps.XZ,
            2.0 * mu * eps.YZ);
    }

    /// <summary>应变能密度 <c>w = ½ σ:ε</c>（应力单位 × 应变，即能量密度）。</summary>
    public static double Work(in Tensor3 sigma, in Tensor3 eps)
        => 0.5 * sigma.DoubleContract(in eps);
}
