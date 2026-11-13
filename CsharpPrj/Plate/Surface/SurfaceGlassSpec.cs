#nullable enable

using System;
using System.Collections.Generic;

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

/// <summary>
/// 玻璃形态参数（与 <c>appearance.ushar</c> 的 <c>glass_blur_sigma / glass_refract_strength /
/// glass_dispersion / glass_fresnel_strength</c> 一一对应）。
/// <para>「该参数从哪一档开始非零」不在这里写死：由声明表的最低非零档推导（<see cref="SurfaceGlassLookTable.FloorOf"/>），
/// 避免与声明形成第二真值。</para>
/// </summary>
public enum SurfaceGlassFeature
{
    /// <summary>模糊 σ。</summary>
    Blur = 0,

    /// <summary>折射强度。</summary>
    Refract = 1,

    /// <summary>色散。</summary>
    Dispersion = 2,

    /// <summary>菲涅尔边缘光。</summary>
    Fresnel = 3,
}

/// <summary>参与选层钳制的单个键（键名 / 实际取值 / 该取值可达的档上限）。</summary>
/// <param name="Key">键（如 <c>budget.quality</c> / <c>backdrop.kind</c> / <c>composition.mode</c> / <c>declared.tier</c>）。</param>
/// <param name="Actual">实际取值（枚举词 / 档名）。</param>
/// <param name="MaxTier">该取值可达的玻璃档上限。</param>
public sealed record SurfaceGlassTierLimit(string Key, string Actual, GlassTier MaxTier);

/// <summary>
/// 选层的**可达性事实**：档不是「夹死就恒 0」，而是逐键可复算。
/// <para><see cref="MaxReachable"/> 只由宿主侧三键（合成 / 背景源 / 预算）取最小；声明上限单独列在 <see cref="Limits"/> 里。</para>
/// </summary>
/// <param name="MaxReachable">宿主当前可达的最高档（声明不参与）。</param>
/// <param name="Limits">全部参与钳制的键（含声明上限）。</param>
public sealed record SurfaceGlassReach(GlassTier MaxReachable, IReadOnlyList<SurfaceGlassTierLimit> Limits)
{
    /// <summary>该档当前是否可达。</summary>
    /// <param name="tier">目标档。</param>
    public bool Reaches(GlassTier tier) => MaxReachable >= tier;

    /// <summary>取第一个达不到该档的键（达不到 ⇒ null）。</summary>
    /// <param name="tier">目标档。</param>
    public SurfaceGlassTierLimit? LimiterOf(GlassTier tier)
    {
        foreach (var limit in Limits)
        {
            if (limit.MaxTier < tier) return limit;
        }

        return null;
    }
}

/// <summary>某形态参数在当前生效档下不可用（附「要求什么 / 实际什么 / 哪个键卡住」）。</summary>
/// <param name="Feature">形态参数。</param>
/// <param name="Required">该参数开始生效的最低档（由声明推导）。</param>
/// <param name="Actual">当前生效档。</param>
/// <param name="LimiterKey">卡住该档的键（<see cref="SurfaceGlassTierLimit.Key"/>；取不到 ⇒ 声明档本身）。</param>
/// <param name="LimiterActual">该键的实际取值。</param>
public sealed record SurfaceGlassFeatureGap(
    SurfaceGlassFeature Feature,
    GlassTier Required,
    GlassTier Actual,
    string LimiterKey,
    string LimiterActual);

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
    /// σ 不在这里换算 —— 唯一换算入口是 <c>MathematicalAlgorithms.Optics.OpticalMath.SigmaFromTransmittance</c>
    /// （两仓单源，禁写第二份公式）。</para>
    /// </summary>
    public SurfaceGlassOptics Optics { get; init; } = SurfaceGlassOptics.None;

    /// <summary>
    /// 选层的可达性事实（逐键：要求什么 / 实际什么 / 卡在哪一档）。
    /// <para><c>null</c> = 无法判定（合成能力未声明 / 材质未声明档），与「可达 / 不可达」是两个事实。</para>
    /// </summary>
    public SurfaceGlassReach? Reach { get; init; }

    /// <summary>
    /// 形态参数的不可用清单：参数值 0 不再同时表示「声明为 0」与「档位达不到」——这里给出后者。
    /// <para>例：色散需 T3，而 WinForms/HTML 的宿主上限都到不了 T3 ⇒ 它出现在本清单，而不是留一个恒 0 的活开关。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassFeatureGap> FeatureGaps { get; init; } = Array.Empty<SurfaceGlassFeatureGap>();

    /// <summary>该形态参数在本档是否真的生效（根档未达 ⇒ false；被档位卡住 ⇒ false）。</summary>
    /// <param name="feature">形态参数。</param>
    public bool FeatureActive(SurfaceGlassFeature feature)
    {
        if (Tier < GlassTier.T0) return false;
        foreach (var gap in FeatureGaps)
        {
            if (gap.Feature == feature) return false;
        }

        return true;
    }

    /// <summary>
    /// 兼容重载（**仅基础契约测试/历史调用**）：生产装配必须走 5 参版本 + 声明表。
    /// <para>生产侧的未登记形态表已改为 <see cref="SurfaceGlassLookTable.Empty"/>（显式 <c>glass-look-undeclared</c>），
    /// 本重载用的私有夹具不会被任何生产路径取到（`SurfaceHostFacts` 默认槽与 `DeclareGlassLook(null)` 都不指向它）。
    /// 删除本重载需同步改 <c>SurfaceFoundationContractTests</c> 的两处调用（不在本批文件归属内）。</para>
    /// </summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="declared">材质声明的层级上限。</param>
    /// <param name="budget">帧预算（可空 ⇒ 不参与钳制）。</param>
    public static SurfaceGlassSpec Clamp(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget)
        => Clamp(composition, backdrop, declared, budget, LegacyTestLook);

    /// <summary>兼容重载专用夹具（旧内置形态值）；**禁止生产路径引用**。</summary>
    private static readonly SurfaceGlassLookTable LegacyTestLook = new(
        new Dictionary<GlassTier, SurfaceGlassLayer>
        {
            [GlassTier.T0] = new(8f, 0f, 0f, 0.35f),
            [GlassTier.T1] = new(12f, 0f, 0f, 0.45f),
            [GlassTier.T2] = new(18f, 0.35f, 0f, 0.55f),
            [GlassTier.T3] = new(24f, 0.55f, 0.25f, 0.65f),
            [GlassTier.T4] = new(32f, 0.75f, 0.45f, 0.75f),
        },
        unchecked((int)0xFFDCEBFF));

    /// <summary>
    /// 选层（唯一入口）：tier = min(声明, 合成上限, 背景源上限, 预算上限)；低于 T0 ⇒ 显式降级。
    /// <para>形态参数必须由声明表给出；未登记形态表的载体走 <see cref="SurfaceGlassLookTable.Empty"/>，
    /// 结果是显式 <c>glass-look-undeclared</c> 降级，而不是一张「碰巧同值」的内置表。</para>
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
        var reach = ReachOf(composition, source, budget, declared.Value);
        var limit = reach.MaxReachable;

        var declaredTier = declared.Value;
        var tier = declaredTier < limit ? declaredTier : limit;
        if (tier < GlassTier.T0)
        {
            return Opaque with
            {
                Reason = "tier-unavailable:" + Value(composition.Reason) + "/" + Value(source.Reason),
                Optics = table.Optics,
                Reach = reach,
            };
        }

        if (!table.TryGet(tier, out var layer))
        {
            return Opaque with
            {
                Reason = "glass-look-undeclared:" + tier,
                Optics = table.Optics,
                Reach = reach,
            };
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
            Reach = reach,
            // 档位达不到的参数在这里显式标「不可用」，而不是留一个读出来恒 0 的活开关。
            FeatureGaps = GapsOf(table, tier, reach),
        };
    }

    /// <summary>逐键求可达上限（宿主三键取最小；声明上限单列）。**唯一的 min 计算点**。</summary>
    private static SurfaceGlassReach ReachOf(
        SurfaceCompositionCapability composition,
        SurfaceBackdropFrame source,
        SurfaceFrameBudget? budget,
        GlassTier declared)
    {
        var limits = new List<SurfaceGlassTierLimit>(4)
        {
            new("composition.mode", composition.Mode.ToString(), composition.MaxTier),
            new("backdrop.kind", source.Kind.ToString(), source.MaxTier),
        };
        if (budget is not null) limits.Add(new("budget.quality", budget.Quality.ToString(), budget.MaxTier));
        limits.Add(new("declared.tier", declared.ToString(), declared));

        var max = limits[0].MaxTier;
        foreach (var limit in limits)
        {
            // 声明上限不参与「宿主可达」，故只对前三个键取最小。
            if (string.Equals(limit.Key, "declared.tier", StringComparison.Ordinal)) continue;
            if (limit.MaxTier < max) max = limit.MaxTier;
        }

        return new SurfaceGlassReach(max, limits);
    }

    /// <summary>当前生效档下不可用的形态参数（门槛取自声明表的最低非零档）。</summary>
    private static IReadOnlyList<SurfaceGlassFeatureGap> GapsOf(
        SurfaceGlassLookTable table, GlassTier tier, SurfaceGlassReach reach)
    {
        var gaps = new List<SurfaceGlassFeatureGap>(4);
        foreach (var feature in Features)
        {
            if (table.FloorOf(feature) is not { } required || tier >= required) continue;

            // 优先报「宿主侧卡住该门槛」的键；都够却仍达不到（= 声明档本身低）时落到声明键。
            var limiter = reach.LimiterOf(required);
            gaps.Add(new SurfaceGlassFeatureGap(
                feature,
                required,
                tier,
                limiter?.Key ?? "declared.tier",
                limiter?.Actual ?? tier.ToString()));
        }

        return gaps.Count == 0 ? Array.Empty<SurfaceGlassFeatureGap>() : (IReadOnlyList<SurfaceGlassFeatureGap>)gaps;
    }

    private static readonly SurfaceGlassFeature[] Features =
    {
        SurfaceGlassFeature.Blur,
        SurfaceGlassFeature.Refract,
        SurfaceGlassFeature.Dispersion,
        SurfaceGlassFeature.Fresnel,
    };

    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) ? "-" : text;
}
