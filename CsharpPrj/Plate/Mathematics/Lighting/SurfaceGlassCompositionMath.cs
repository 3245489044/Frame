#nullable enable

using System;
using MathematicalAlgorithms.Optics;

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// 玻璃合成的**像素空间**口径（引擎着色器与宿主泵共用，禁两侧各写字面量）。
/// <para>玻璃参数（模糊/折射/色散强度）是档位给出的**无量纲强度**，必须由本类换算成像素位移；
/// 直接把强度当 UV 用会让折射退化成亚像素级、视觉上等于没做。</para>
/// </summary>
public static class SurfaceGlassCompositionMath
{
    /// <summary>折射强度 1.0 对应的最大像素位移（作用于卡片边缘、edgeProx=1 处）。</summary>
    public const float RefractionPixelScale = 26f;

    /// <summary>色散强度 1.0 对应的最大像素位移（R/B 通道各偏一半）。</summary>
    public const float DispersionPixelScale = 9f;

    /// <summary>
    /// 折射偏离比的参考折射率（BK7 玻璃 ≈1.5）：<see cref="IorDeviationRatio"/> 以它为 1.0，
    /// 使声明 <c>glass_ior=1.5</c> 时旧观感逐位不变，只有偏离参考值才改变像素。
    /// </summary>
    public const float ReferenceIor = 1.5f;

    /// <summary>
    /// 折射偏离比所用的名义入射角正弦（卡面正视 + 少量斜视）：<c>sinθ=0.5</c> 即 θ≈30°。
    /// <para>它不是「第二个光真源」——只用于把折射率换成**无量纲偏离比**；实际光仍由光帧唯一提供。</para>
    /// </summary>
    public const float RefractionIncidentSinTheta = 0.5f;

    /// <summary>边缘倒角宽度相对圆角半径的比例（决定折射/色散的作用带宽度）。</summary>
    public const float BevelRadiusRatio = 0.35f;

    /// <summary>倒角最小宽度（像素）：小圆角也要有可见的边缘带。</summary>
    public const float MinBevelPixels = 8f;

    /// <summary>
    /// 绘制项 <c>Flags</c> 的「介质已声明」位（低字节 0..2 仍是 <c>SurfaceDrawFlags</c>；位 3 留空）。
    /// <para>它是**事实位**而不是哨兵：把「无介质」与「T=0 的全挡介质」分开，禁止用 255/0 之类的值域巧合压平。</para>
    /// </summary>
    public const uint MediumDeclaredFlag = 8u;

    /// <summary>透射率在 <c>Flags</c> 中的位偏移（高字节；低字节留给标志位）。</summary>
    public const int TransmissionShift = 8;

    /// <summary>
    /// 介质透射率 → 出口不透明度（唯一关系：<c>α = 1 − T</c>）。转发 <see cref="OpticalMath.OpacityFromTransmittance"/>。
    /// </summary>
    /// <param name="transmittance">透射率（非有限值按 1 处理 ⇒ 不吸收）。</param>
    public static float OpacityFromTransmittance(float transmittance)
        => OpticalMath.OpacityFromTransmittance(transmittance);

    /// <summary>透射率 → 8 位定点（唯一量化口；四舍五入）。</summary>
    /// <param name="transmittance">透射率（非有限值按 1 处理）。</param>
    public static int QuantizeTransmission(float transmittance)
    {
        var t = float.IsFinite(transmittance) ? Math.Clamp(transmittance, 0f, 1f) : 1f;
        return (int)Math.Round(t * 255f, MidpointRounding.AwayFromZero);
    }

    /// <summary>8 位定点 → 透射率（唯一反量化口；越界夹取）。</summary>
    /// <param name="quantized">8 位定点（0..255）。</param>
    public static float DequantizeTransmission(int quantized)
        => Math.Clamp(quantized, 0, 255) / 255f;

    /// <summary>
    /// 单位深度透射率 → 消光系数：<c>σ = −ln τ</c>。转发 <see cref="OpticalMath.SigmaFromTransmittance"/>（唯一实现）。
    /// <para>σ 的单位是「1/声明深度单位」，与厚度同域。</para>
    /// </summary>
    /// <param name="transmittancePerDepthUnit">单位深度透射率 τ。</param>
    public static float SigmaPerDepthUnit(float transmittancePerDepthUnit)
        => OpticalMath.SigmaFromTransmittance(transmittancePerDepthUnit);

    /// <summary>
    /// 整板透射率 <c>T = exp(−σ·d)</c>：声明厚度 <paramref name="thicknessUnits"/> 与 σ 同域，
    /// 这是**唯一**把「厚度 + 透射率」变成像素不透明度的换算口（替代旧的常数混合权重）。
    /// <para>转发 <see cref="OpticalMath.TransmissionOf"/>；非正/非有限参数 ⇒ T=1（不吸收）。</para>
    /// </summary>
    /// <param name="sigmaPerDepthUnit">消光系数（1/深度单位）。</param>
    /// <param name="thicknessUnits">板厚（深度单位）。</param>
    public static float TransmissionOf(float sigmaPerDepthUnit, float thicknessUnits)
        => OpticalMath.TransmissionOf(sigmaPerDepthUnit, thicknessUnits);

    /// <summary>
    /// 折射率 → 无量纲偏离比（以 <see cref="ReferenceIor"/> 为 1.0）：<c>tan(asin(sinθ/n))</c> 的比值。
    /// <para>用途：把声明 <c>glass_ior</c> 折算进**已有的**无量纲折射强度槽位，不新增 b0 字段
    /// （b0 声明由 <c>SurfaceShader.SurfaceItemLayout</c> 的字段表注入；扩字段必须同时改该表与写入点）。
    /// <c>n=1</c> ⇒ 0（无折射），<c>n=ReferenceIor</c> ⇒ 1.0（旧观感不变），<c>n&gt;ReferenceIor</c> ⇒ &lt;1（偏离角更小，位移更短）。</para>
    /// </summary>
    /// <param name="ior">折射率（≥1）。</param>
    public static float IorDeviationRatio(float ior)
    {
        if (!float.IsFinite(ior) || ior <= 1f) return 0f;

        var sinTheta = Math.Clamp(RefractionIncidentSinTheta, 0f, 1f);
        var actual = OpticalMath.RefractionSlope(sinTheta, ior);
        var reference = OpticalMath.RefractionSlope(sinTheta, ReferenceIor);
        return reference <= 0f ? 0f : actual / reference;
    }

    /// <summary>
    /// 把「介质已声明 + 透射率」编进 <c>Flags</c>（唯一编码点；着色器按同一位移/位解码）。
    /// </summary>
    /// <param name="flags">原始标志位（低字节，原样保留）。</param>
    /// <param name="mediumDeclared">是否声明了介质体积。</param>
    /// <param name="transmittance">透射率（仅 <paramref name="mediumDeclared"/> 为真时编码）。</param>
    public static uint PackTransmission(uint flags, bool mediumDeclared, float transmittance)
    {
        var low = flags & 0xFFu;
        if (!mediumDeclared) return low;

        var quantized = QuantizeTransmission(transmittance) & 0xFF;
        return low | MediumDeclaredFlag | ((uint)quantized << TransmissionShift);
    }

    /// <summary>
    /// 把背景纹理原点换算成**卡片相对**原点（DIP）。
    /// <para>背景帧的 <c>OriginX/Y</c> 是屏幕 DIP；着色器需要的是「卡片左上角在背景纹理里的位置」。</para>
    /// </summary>
    public static float CardRelativeOrigin(float backdropOriginDip, double cardOriginDip)
        => (float)(backdropOriginDip - cardOriginDip);

    /// <summary>
    /// 同一换算的像素形式（按背景自身 DPI）。
    /// <para><paramref name="backdropDpi"/> ≤ 0（DPI 未知/控件未就绪）时按 96 DPI 处理，即 1.0 倍 —— 这是本函数对
    /// 「DPI 无效」的唯一定义，调用方不得再自行写 <c>dpi &gt; 0 ? dpi/96f : 1f</c> 或裸 <c>dpi/96f</c>。</para>
    /// </summary>
    public static float ToBackdropPixels(float dip, int backdropDpi)
    {
        var scale = backdropDpi > 0 ? backdropDpi / 96f : 1f;
        return dip * scale;
    }
}
