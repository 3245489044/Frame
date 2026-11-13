using System;
using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 内核拥有的光学换算（Frame 不复制公式）：σ=−ln τ（<c>PenetrationKernel.SigmaFromTransmittance</c>）
/// 与 sRGB→线性（<c>LinearColor.FromSrgb8</c>）。由同时引用内核的装配方实现并注入。
/// </summary>
public interface ISurfaceVolumeOpticsPort
{
    /// <summary>单位深度透射率 τ → 消光（1/厚度单位）；τ≤0 或非有限 ⇒ 抛（内核同口径）。</summary>
    /// <param name="transmittancePerUnit">声明透射率（每厚度单位）。</param>
    float ExtinctionPerUnit(float transmittancePerUnit);

    /// <summary>声明吸收色（打包 ARGB）→ 线性光染色。</summary>
    /// <param name="argb">0xAARRGGBB（alpha 不参与介质色）。</param>
    SurfaceVolumeTint DecodeAbsorbColor(int argb);
}

/// <summary>装配坐标系参数（唯一来源由调用方给，本层不造缺省）。</summary>
public readonly record struct SurfaceVolumeAssemblyParameters
{
    /// <summary>一个声明厚度单位折算的 DIP（设计 §2.1 的 <c>DepthUnitDip</c>；取值依据属待裁决 D8）。</summary>
    public float DepthUnitDip { get; init; }

    /// <summary>斜视折算 <c>1/cosθ</c>（正视 = 1）。</summary>
    public float ObliqueScale { get; init; }

    /// <summary>正视、给定厚度单位。</summary>
    /// <param name="depthUnitDip">一个厚度单位的 DIP。</param>
    public SurfaceVolumeAssemblyParameters(float depthUnitDip)
    {
        DepthUnitDip = depthUnitDip;
        ObliqueScale = 1f;
    }

    /// <summary>装配前校验（非法参数 ⇒ 抛，禁静默夹取）。</summary>
    /// <param name="origin">归因。</param>
    public void Validate(string origin)
    {
        if (!(DepthUnitDip > 0f) || !float.IsFinite(DepthUnitDip))
            throw new ArgumentOutOfRangeException(
                origin, $"厚度单位必须为有限正数（DepthUnitDip={DepthUnitDip}）");
        if (!(ObliqueScale > 0f) || !float.IsFinite(ObliqueScale))
            throw new ArgumentOutOfRangeException(
                origin, $"斜视折算必须为有限正数（ObliqueScale={ObliqueScale}）");
    }
}

/// <summary>
/// 单层体积装配输入（运行时规格的载体无关投影）。
/// <para>每个字段都来自「声明」：未声明一律 <see cref="Declared{T}.Undeclared"/>，禁由本层补缺省。
/// 声明原语（<c>SurfaceLayerSpec.Depth/Thickness</c>、材质光学令牌）由上游绑定方投影成此形态。</para>
/// <para>z 区间只由 <see cref="NearDepthDip"/> + <see cref="ThicknessUnits"/> 决定；远端 = 近端 + 厚度（单真值）。</para>
/// </summary>
public sealed record SurfaceVolumeLayerInput
{
    /// <summary>卡键（归因用，不参与求值）。</summary>
    public string CardKey { get; init; } = string.Empty;

    /// <summary>层名（归因用）。</summary>
    public string LayerName { get; init; } = string.Empty;

    /// <summary>材质名（归因用）。</summary>
    public string MaterialName { get; init; } = string.Empty;

    /// <summary>屏幕矩形左界（DIP）。</summary>
    public float MinXDip { get; init; }

    /// <summary>屏幕矩形上界（DIP）。</summary>
    public float MinYDip { get; init; }

    /// <summary>屏幕矩形右界（DIP）。</summary>
    public float MaxXDip { get; init; }

    /// <summary>屏幕矩形下界（DIP）。</summary>
    public float MaxYDip { get; init; }

    /// <summary>圆角半径（DIP；≤0 = 直角）。</summary>
    public float CornerRadiusDip { get; init; }

    /// <summary>声明序秩（<c>OrderedKeys</c> 下标）：只作同深度并列的末位裁决。</summary>
    public int OrderedRank { get; init; }

    /// <summary>
    /// 所属卡的已烘面下标（同一代次内唯一、与卡一一对应；0 = 未赋号）。
    /// <para>它是全序第四键，也是 D=1/D≥2 把「像素属于哪张卡」对上的唯一凭据，装配方必须按卡赋号。</para>
    /// </summary>
    public int FaceId { get; init; }

    /// <summary>沿视线近端深度（DIP）；未声明 ⇒ 不产体积（不得补 0）。</summary>
    public Declared<float> NearDepthDip { get; init; }

    /// <summary>声明厚度（厚度单位；未声明 ≠ 0，0 = 显式零厚度薄片）。</summary>
    public Declared<float> ThicknessUnits { get; init; }

    /// <summary>声明透射率 τ（每厚度单位）；未声明 ⇒ σ 不可得，不产体积。</summary>
    public Declared<float> TransmittancePerUnit { get; init; }

    /// <summary>声明折射率 n（无量纲）；未声明 ⇒ 不伪造 1。</summary>
    public Declared<float> Ior { get; init; }

    /// <summary>声明吸收色（打包 ARGB）；未声明 ⇒ 不伪造透明。</summary>
    public Declared<int> AbsorbColorArgb { get; init; }
}
