#nullable enable

using System;

namespace UiBackend;

/// <summary>真玻璃分层（T0 页内模糊 → T4 3D 场景玻璃）；<see cref="Unsupported"/> = 未达层。</summary>
public enum GlassTier
{
    /// <summary>未达任何玻璃层（不得伪装）。</summary>
    Unsupported = -1,

    /// <summary>页内真模糊（内容自身可被模糊）。</summary>
    T0 = 0,

    /// <summary>整窗 DWM 材料。</summary>
    T1 = 1,

    /// <summary>快照毛玻璃（父级/窗口快照 + 模糊）。</summary>
    T2 = 2,

    /// <summary>逐像素桌面透明（分层窗口 + 捕获）。</summary>
    T3 = 3,

    /// <summary>3D 场景玻璃（引擎合成）。</summary>
    T4 = 4,
}

/// <summary>未达层时的显式降级形态。</summary>
public enum SurfaceGlassFallback
{
    /// <summary>不透明面（无玻璃）。</summary>
    Opaque = 0,

    /// <summary>声明式近似（渐变/丝带，**不是**真玻璃）。</summary>
    Emulated = 1,

    /// <summary>不可渲染（调用方必须记账并跳过）。</summary>
    Unsupported = 2,
}

/// <summary>
/// 玻璃规格（**选层结论**）：层级由「合成能力 ∩ 背景源 ∩ 预算 ∩ 声明上限」取最小。
/// <para>参数只描述形态上限，光由 <see cref="SurfaceLightFrame"/> 唯一提供。</para>
/// </summary>
/// <param name="Tier">生效层。</param>
/// <param name="BlurSigma">模糊半径（DIP；0 = 不模糊）。</param>
/// <param name="RefractStrength">折射强度（0..1）。</param>
/// <param name="Dispersion">色散（0..1）。</param>
/// <param name="FresnelStrength">菲涅尔边缘强度（0..1）。</param>
/// <param name="TintArgb">玻璃染色（0xAARRGGBB）。</param>
/// <param name="Fallback">未达层时的降级形态。</param>
/// <param name="Reason">选层原因码（降级/钳制可追溯）。</param>
public sealed record SurfaceGlassSpec(
    GlassTier Tier,
    float BlurSigma,
    float RefractStrength,
    float Dispersion,
    float FresnelStrength,
    int TintArgb,
    SurfaceGlassFallback Fallback,
    string Reason = "")
{
    /// <summary>不透明面（未达层）。</summary>
    public static readonly SurfaceGlassSpec Opaque = new(
        GlassTier.Unsupported, 0f, 0f, 0f, 0f, unchecked((int)0xFF000000),
        SurfaceGlassFallback.Opaque, "glass-unsupported");

    /// <summary>是否有真模糊（≥T0 且半径 &gt; 0）。</summary>
    public bool SupportsBlur => Tier >= GlassTier.T0 && BlurSigma > 0f;

    /// <summary>
    /// 体积光学声明值（τ/吸收色/Ior/随深度模糊/板厚；未声明字段为 <c>null</c>）。
    /// <para>与选层结论独立：即便本卡未达玻璃层，声明过的体积光学仍是事实，故各返回路径都带上它。
    /// σ 不在这里换算 —— 唯一换算入口是 <c>GameEditor.Surface.SurfaceGlassContract.SigmaPerDepthUnit</c>
    /// （Frame 不可反向引用引擎程序集，禁写第二份公式）。</para>
    /// </summary>
    public SurfaceGlassOptics Optics { get; init; } = SurfaceGlassOptics.None;

    /// <summary>
    /// 选层（唯一入口）：tier = min(声明, 合成上限, 背景源上限, 预算上限)；低于 T0 ⇒ 显式降级。
    /// </summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="declared">材质声明的层级上限（<c>null</c> = 未声明，与「不可用」区分）。</param>
    /// <param name="budget">帧预算（可空 ⇒ 不参与钳制）。</param>
    public static SurfaceGlassSpec Clamp(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget)
        => Clamp(composition, backdrop, declared, budget, SurfaceGlassLookTable.BuiltIn);

    /// <summary>
    /// 选层（声明值版）：形态参数从 <paramref name="look"/> 读取，本类型不再按 tier 硬编码。
    /// </summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="declared">材质声明的层级上限（<c>null</c> = 未声明，与「不可用」区分）。</param>
    /// <param name="budget">帧预算（可空 ⇒ 不参与钳制）。</param>
    /// <param name="look">玻璃形态声明表（<c>null</c> ⇒ 未装配，显式降级）。</param>
    public static SurfaceGlassSpec Clamp(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget,
        SurfaceGlassLookTable? look)
    {
        var table = look ?? SurfaceGlassLookTable.Empty;
        if (composition is null)
        {
            return Opaque with { Reason = "composition-missing", Optics = table.Optics };
        }

        if (declared is null)
        {
            // Unknown ≠ NotApplicable：材质未声明层级不得用 T0 兜底（E-12）。
            return Opaque with { Reason = "glass-undeclared", Optics = table.Optics };
        }

        var source = backdrop ?? SurfaceBackdropFrame.Unavailable;
        var limit = composition.MaxTier;
        if (budget is not null && budget.MaxTier < limit) limit = budget.MaxTier;
        if (source.MaxTier < limit) limit = source.MaxTier;

        var declaredTier = declared.Value;
        var tier = declaredTier < limit ? declaredTier : limit;
        if (tier < GlassTier.T0)
        {
            return Opaque with
            {
                Reason = "tier-unavailable:" + Value(composition.Reason) + "/" + Value(source.Reason),
                Optics = table.Optics,
            };
        }

        if (!table.TryGet(tier, out var layer))
        {
            return Opaque with { Reason = "glass-look-undeclared:" + tier, Optics = table.Optics };
        }

        var reason = tier < declaredTier ? "tier-clamped" : string.Empty;
        // 预算的模糊上限是 BlurSigma 的唯一钳制点：着色器按本值算模糊占比，超限必须在此降级而不是交给下游。
        var blurSigma = layer.BlurSigma;
        if (budget is { MaxBlurSigma: > 0f } && blurSigma > budget.MaxBlurSigma)
        {
            blurSigma = budget.MaxBlurSigma;
            // Reason 是单码字段（词表闭集）：两者同时命中时取更具体的 blur-clamped，层差可由 Tier≠Declared 推出。
            reason = "blur-clamped";
        }

        return new SurfaceGlassSpec(
            tier,
            blurSigma,
            layer.RefractStrength,
            layer.Dispersion,
            layer.FresnelStrength,
            table.TintArgb,
            SurfaceGlassFallback.Opaque,
            reason)
        {
            // 体积光学随选层结论下发（声明值原样；未声明字段保持 null）。
            Optics = table.Optics,
        };
    }

    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) ? "-" : text;
}
