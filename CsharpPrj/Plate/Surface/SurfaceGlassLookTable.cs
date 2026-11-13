#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>某一玻璃层的形态参数（声明值；光仍由 <see cref="SurfaceLightFrame"/> 唯一提供）。</summary>
/// <param name="BlurSigma">模糊半径（DIP；0 = 不模糊）。</param>
/// <param name="RefractStrength">折射强度（0..1）。</param>
/// <param name="Dispersion">色散（0..1）。</param>
/// <param name="FresnelStrength">菲涅尔边缘强度（0..1）。</param>
public readonly record struct SurfaceGlassLayer(
    float BlurSigma,
    float RefractStrength,
    float Dispersion,
    float FresnelStrength);

/// <summary>
/// 体积光学声明值（<c>glass_transmittance / glass_absorb_color / glass_ior / glass_blur_per_depth / glass_thickness</c>）。
/// <para>全部可空：<c>null</c> = 该令牌未声明（Unknown），与声明值 0/1 是两个事实，禁按缺省补齐。</para>
/// <para>单位：τ 与厚度都用「声明深度单位」（<c>appearance.ushar</c> 的中性体积坐标系，1 单位 = 1 个 z 步），
/// 因此 σ = −ln τ 的单位是 1/声明深度单位。<b>本类型不把深度单位换成 DIP 或 cm</b>：
/// 唯一的物理换算桥是 <c>PenetrationContract.CmPerDip = 2.54/96</c>，只在「世界光学 1/cm ↔ 穿透 1/DIP」那一侧使用；
/// <c>SurfaceLightFieldProbe</c> 的 <c>0.6 cm/DIP</c> 只做 UI→世界格的位置映射，与 σ/厚度无关。两桥禁混算（差 22.68 倍）。</para>
/// </summary>
/// <param name="TransmittancePerDepthUnit">单位深度透射率 τ（每声明深度单位；1 = 全透）。</param>
/// <param name="AbsorbColorArgb">介质吸收色（sRGB 8 位打包 0xRRGGBB；线性化只在消费者唯一入口做）。</param>
/// <param name="Ior">折射率（无量纲，≥1；1 = 无折射位移）。</param>
/// <param name="BlurPerDepth">背景核宽随深度增长系数（σ 单位/深度单位；0 = 不分深度模糊）。</param>
/// <param name="ThicknessDepthUnits">板厚（声明深度单位；0 = 零厚薄片，不参与积分）。</param>
public readonly record struct SurfaceGlassOptics(
    float? TransmittancePerDepthUnit,
    int? AbsorbColorArgb,
    float? Ior,
    float? BlurPerDepth,
    float? ThicknessDepthUnits)
{
    /// <summary>未声明（全部 Unknown）。</summary>
    public static readonly SurfaceGlassOptics None = default;
}

/// <summary>
/// 玻璃形态声明表（tier → 参数 + 染色）：**唯一值源**是 <c>appearance.ushar</c> 的
/// <c>glass_*</c> 令牌；本类型只承载装配期读取结果，不做档位硬编码。
/// </summary>
public sealed class SurfaceGlassLookTable
{
    private readonly IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> _layers;

    /// <summary>空表：未装配声明 ⇒ 选层显式降级（不得伪造玻璃形态）。</summary>
    public static readonly SurfaceGlassLookTable Empty = new(
        new Dictionary<GlassTier, SurfaceGlassLayer>(), unchecked((int)0xFF000000));

    /// <summary>
    /// 历史内置形态（仅用于无声明装配的纯函数调用/单元契约；生产装配必须传入声明表）。
    /// </summary>
    public static readonly SurfaceGlassLookTable BuiltIn = new(
        new Dictionary<GlassTier, SurfaceGlassLayer>
        {
            [GlassTier.T0] = new(8f, 0f, 0f, 0.35f),
            [GlassTier.T1] = new(12f, 0f, 0f, 0.45f),
            [GlassTier.T2] = new(18f, 0.35f, 0f, 0.55f),
            [GlassTier.T3] = new(24f, 0.55f, 0.25f, 0.65f),
            [GlassTier.T4] = new(32f, 0.75f, 0.45f, 0.75f),
        },
        unchecked((int)0xFFDCEBFF));

    /// <summary>构造声明表（无体积光学声明）。</summary>
    /// <param name="layers">tier → 形态。</param>
    /// <param name="tintArgb">玻璃染色（0xAARRGGBB）。</param>
    public SurfaceGlassLookTable(
        IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> layers,
        int tintArgb)
        : this(layers, tintArgb, SurfaceGlassOptics.None)
    {
    }

    /// <summary>构造声明表（含体积光学声明值）。</summary>
    /// <param name="layers">tier → 形态。</param>
    /// <param name="tintArgb">玻璃染色（0xAARRGGBB）。</param>
    /// <param name="optics">体积光学声明值（未声明字段为 <c>null</c>）。</param>
    public SurfaceGlassLookTable(
        IReadOnlyDictionary<GlassTier, SurfaceGlassLayer> layers,
        int tintArgb,
        SurfaceGlassOptics optics)
    {
        _layers = layers ?? throw new ArgumentNullException(nameof(layers));
        TintArgb = tintArgb;
        Optics = optics;
    }

    /// <summary>玻璃染色（0xAARRGGBB）。</summary>
    public int TintArgb { get; }

    /// <summary>体积光学声明值（与档位无关的全局声明；未声明字段为 <c>null</c>）。</summary>
    public SurfaceGlassOptics Optics { get; }

    /// <summary>是否装配了声明形态。</summary>
    public bool IsDeclared => _layers.Count > 0;

    /// <summary>取某层形态（未声明 ⇒ false）。</summary>
    /// <param name="tier">玻璃层。</param>
    /// <param name="layer">形态。</param>
    public bool TryGet(GlassTier tier, out SurfaceGlassLayer layer)
        => _layers.TryGetValue(tier, out layer);
}
