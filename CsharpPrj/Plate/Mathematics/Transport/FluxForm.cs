namespace MathematicalAlgorithms.Transport;

/// <summary>
/// 守恒通量形式的唯一落点：面速度取两侧格心算术平均，界面通量取迎风格式。
/// <para>全部方法为纯函数，遍历顺序固定；不读时间、不读随机源。</para>
/// </summary>
public static class FluxForm
{
    /// <summary>面速度：两侧格心速度的算术平均。</summary>
    public static double FaceVelocity(double left, double right) => 0.5 * (left + right);

    /// <summary>
    /// 一维迎风面通量（带符号）：<c>u&gt;0</c> 取左侧、<c>u&lt;0</c> 取右侧、<c>u=0</c> 返回 0。
    /// <para>返回值单位 = 被输运量 / (cm²·s)；乘面积与时间即质量。</para>
    /// </summary>
    public static double UpwindFaceFlux(double faceVelocity, double left, double right)
    {
        if (faceVelocity > 0.0)
            return faceVelocity * left;
        if (faceVelocity < 0.0)
            return faceVelocity * right;
        return 0.0;
    }

    /// <summary>一维净散度 <c>(rightFlux - leftFlux) / step</c>（单位时间、单位体积的增量）。</summary>
    public static double NetDivergence(double leftFlux, double rightFlux, double stepCm)
    {
        if (!(stepCm > 0.0) || !double.IsFinite(stepCm))
            throw new ArgumentOutOfRangeException(nameof(stepCm), stepCm, "格步长必须是有限正数");
        return (rightFlux - leftFlux) / stepCm;
    }

    /// <summary>单面密度减量系数：<c>dt / step × |u| × limiter</c>（乘施主密度即减量）。</summary>
    internal static double TransferCoefficient(double dtOverStep, double velocity, double limiter)
        => dtOverStep * Math.Abs(velocity) * limiter;
}
