#nullable enable

using System;

namespace MathematicalAlgorithms.Optics;

/// <summary>
/// 穿透/玻璃光学的**标量法则唯一实现**：<c>σ = −ln τ</c>、<c>τ = σ·d</c>、<c>T = exp(−τ)</c>、
/// <c>α = 1 − T</c>、折射斜率 <c>tan(asin(sinθ/n))</c>。
/// <para>引擎穿透内核（<c>GameEditor.VirtualMatrix</c>）与 Frame 宿主侧（<c>Share.SurfacePaint</c>、
/// <c>MathematicalAlgorithms.Lighting</c>）都只准调用本类；任一侧再写字面量即第二份实现。</para>
/// <para><b>不在本类</b>：8 位定点透射率 ABI（<c>Flags</c> 高字节编码）、GPU 着色器正文——那是设备语义。</para>
/// </summary>
public static class OpticalMath
{
    /// <summary>
    /// 单位深度透射率 → 消光系数：<c>σ = −ln τ</c>（唯一换算口）。
    /// <para>τ 必须为有限正数；<c>τ ≥ 1</c> ⇒ 0（全透）。τ=0 的「全挡」请用有限 σ + 有限厚度表达，禁造无穷大。</para>
    /// </summary>
    /// <param name="transmittancePerDepthUnit">单位深度透射率 τ。</param>
    public static float SigmaFromTransmittance(float transmittancePerDepthUnit)
    {
        if (!(transmittancePerDepthUnit > 0f) || !float.IsFinite(transmittancePerDepthUnit))
            throw new ArgumentOutOfRangeException(
                nameof(transmittancePerDepthUnit), $"透射率必须为有限正数（{transmittancePerDepthUnit}）");

        return transmittancePerDepthUnit >= 1f ? 0f : -MathF.Log(transmittancePerDepthUnit);
    }

    /// <summary>光学厚度 <c>τ = σ·d</c>（消光 × 程长）；任一非正 ⇒ 0。</summary>
    /// <param name="sigmaPerDepthUnit">消光系数（1/程长单位）。</param>
    /// <param name="pathLength">程长（与 σ 同单位域）。</param>
    public static float OpticalDepth(float sigmaPerDepthUnit, float pathLength)
        => sigmaPerDepthUnit <= 0f || pathLength <= 0f ? 0f : sigmaPerDepthUnit * pathLength;

    /// <summary>Beer–Lambert 透射率 <c>T = exp(−τ)</c>（τ ≤ 0 ⇒ 1）。</summary>
    /// <param name="opticalDepth">光学厚度 τ。</param>
    public static float TransmittanceOf(float opticalDepth)
        => opticalDepth <= 0f ? 1f : MathF.Exp(-opticalDepth);

    /// <summary>
    /// 整板透射率 <c>T = exp(−σ·d)</c>：把「消光 + 板厚」一步折成像素透射率。
    /// <para>非有限/非正 σ 或板厚 ⇒ 1（不吸收），与旧宿主口径逐值一致。</para>
    /// </summary>
    /// <param name="sigmaPerDepthUnit">消光系数（1/深度单位）。</param>
    /// <param name="thicknessUnits">板厚（与 σ 同域）。</param>
    public static float TransmissionOf(float sigmaPerDepthUnit, float thicknessUnits)
    {
        if (!(sigmaPerDepthUnit > 0f) || !float.IsFinite(sigmaPerDepthUnit)) return 1f;
        if (!(thicknessUnits > 0f) || !float.IsFinite(thicknessUnits)) return 1f;

        return TransmittanceOf(OpticalDepth(sigmaPerDepthUnit, thicknessUnits));
    }

    /// <summary>透射率 → 出口不透明度（唯一关系：<c>α = 1 − T</c>；非有限按 1 ⇒ 不吸收）。</summary>
    /// <param name="transmittance">透射率。</param>
    public static float OpacityFromTransmittance(float transmittance)
    {
        var t = float.IsFinite(transmittance) ? Math.Clamp(transmittance, 0f, 1f) : 1f;
        return 1f - t;
    }

    /// <summary>
    /// 单段折射斜率 <c>tan(asin(sinθ/n))</c>：位移 = 程长 × 本值。
    /// <para>与 <c>SurfaceGlassCompositionMath.IorDeviationRatio</c> 的分子/分母同式（后者是两支之比）。</para>
    /// </summary>
    /// <param name="incidentSinTheta">入射角正弦（0..1）。</param>
    /// <param name="ior">折射率（≥1；空气 = 1）。</param>
    public static float RefractionSlope(float incidentSinTheta, float ior)
        => MathF.Tan(MathF.Asin(Math.Clamp(incidentSinTheta / ior, 0f, 1f)));
}
