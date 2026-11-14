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

/// <summary>
/// 形态参数对背板像素的依赖（**唯一分类点**）：依赖项在内容为空/平坦时被摘除，其余项不依赖背板。
/// <para>依赖 = 需要「背后像素」才产生可观测结果；染色（<see cref="SurfaceGlassSpec.TintArgb"/>）与
/// 润边（<see cref="SurfaceGlassFeature.Fresnel"/>）不依赖背板，内阴影在层声明面（不在本规格）。</para>
/// </summary>
public static class SurfaceGlassOpticsDependency
{
    /// <summary>该形态参数是否依赖背板像素（模糊 / 折射 / 色散）。</summary>
    /// <param name="feature">形态参数。</param>
    public static bool DependsOnBackdrop(this SurfaceGlassFeature feature)
        => feature is SurfaceGlassFeature.Blur
            or SurfaceGlassFeature.Refract
            or SurfaceGlassFeature.Dispersion;
}

/// <summary>参与选层钳制的单个键（键名 / 实际取值 / 该取值可达的档上限）。</summary>
/// <param name="Key">键（如 <c>budget.quality</c> / <c>backdrop.kind</c> / <c>backdrop.state</c> / <c>composition.mode</c> / <c>declared.tier</c>）。</param>
/// <param name="Actual">实际取值（枚举词 / 档名）。</param>
/// <param name="MaxTier">该取值可达的玻璃档上限。</param>
public sealed record SurfaceGlassTierLimit(string Key, string Actual, GlassTier MaxTier);

/// <summary>
/// 选层的**可达性事实**：档不是「夹死就恒 0」，而是逐键可复算。
/// <para><see cref="MaxReachable"/> 只由宿主侧键（合成 / 背景源 / 预算 / 载体兑现）取最小；声明上限单独列在 <see cref="Limits"/> 里。</para>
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

/// <summary>
/// 帧预算对模糊 σ 的钳制（**独立事实**：与档位钳制不共用一个字符串，也不与成员键并列成一条原因）。
/// </summary>
/// <param name="DeclaredSigma">本档声明值（钳制前）。</param>
/// <param name="AppliedSigma">实际下发值（= 预算上限）。</param>
/// <param name="MaxSigma">预算给出的上限（<see cref="SurfaceFrameBudget.MaxBlurSigma"/>）。</param>
public sealed record SurfaceGlassBlurClamp(float DeclaredSigma, float AppliedSigma, float MaxSigma);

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

/// <summary>
/// 光学项的**内容型降级**（档位不变，只摘掉依赖背板像素的参数）。
/// <para>与 <see cref="SurfaceGlassFeatureGap"/> 是两类事实：Gap = 该档根本到不了该参数的门槛；
/// 本记录 = 档位够、但背板内容为空/平坦，参数被主动摘除。二者不得合并成同一个清单。</para>
/// </summary>
/// <param name="Feature">被摘的光学项。</param>
/// <param name="Key">判定键（固定 <c>backdrop.content</c>）。</param>
/// <param name="Actual">实际取值（<c>Empty</c> / <c>Flat</c>）。</param>
/// <param name="Reason">原因码（<c>glass-optics-degraded:&lt;Key&gt;=&lt;Actual&gt;</c>；逐项同码）。</param>
public sealed record SurfaceGlassOpticsDegrade(
    SurfaceGlassFeature Feature,
    string Key,
    string Actual,
    string Reason);

/// <summary>
/// 某计算路径在本次选层下的**兑现视图**：这一档声明了哪几项、这条路径真的兑现哪几项。
/// <para>名字是机器可读的 <c>T&lt;tier&gt;/&lt;compute&gt;/optics=&lt;a+b+c&gt;</c>（固定序 blur→refract→dispersion，空集写 <c>none</c>）；
/// 同一完整名 ⇔ 同一算路 + 同一光学项集合（名字里就是这两件事本身，天然可对拍）。</para>
/// </summary>
/// <param name="Compute">计算路径。</param>
/// <param name="Name">完整名（如 <c>T2/cpu/optics=blur</c>；可 grep / 可排序；不含空格与自然语言）。</param>
/// <param name="Delivered">已兑现的档位项（依赖背板的三项；按固定序）。</param>
/// <param name="Missing">未兑现的档位项（依赖背板的三项；按固定序）。</param>
/// <param name="Degraded">本次实际摘除的项（档位项 + 叠加项；只描述事实，不生成词表条目）。</param>
public sealed record SurfaceGlassDeliveryView(
    SurfaceGlassCompute Compute,
    string Name,
    IReadOnlyList<SurfaceGlassFeature> Delivered,
    IReadOnlyList<SurfaceGlassFeature> Missing,
    IReadOnlyList<SurfaceGlassFeature> Degraded);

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
/// 载体对 <c>backdrop</c> 图元的兑现等级（玻璃准入的唯一判据输入）。
/// <para>来源单点：能力矩阵三态经 <c>SurfaceCapabilityContract.AdmissionOf</c> 映射一次；
/// 别处读到的是本等级或它派生出的结论，禁止再把 <c>emulated</c> 各自解释一遍。</para>
/// </summary>
public enum SurfaceBackdropAdmission
{
    /// <summary>未判定（载体/通道未声明）；与「不支持」是两个事实。</summary>
    Unknown = 0,

    /// <summary>该载体做不到真 backdrop（本槽在该载体上不是玻璃）。</summary>
    Unsupported = 1,

    /// <summary>近似兑现（如玻璃色拌进底色）：计入玻璃，但必须记降级。</summary>
    Emulated = 2,

    /// <summary>原生兑现。</summary>
    Supported = 3,
}

/// <summary>
/// 兑现判据（**唯一**）：<see cref="SurfaceBackdropAdmission.Emulated"/> 计入，<see cref="SurfaceBackdropAdmission.Unsupported"/> 不计入，
/// <see cref="SurfaceBackdropAdmission.Unknown"/> 不据此否决（未判定由档位链的其他键裁决，不静默当作不支持）。
/// <para>契约逐槽裁决（<c>SurfaceCapabilityContract.Words</c>）与合成放行（<see cref="SurfaceGlassSpec.EmitsBackdrop"/>）共用本判据。</para>
/// </summary>
public static class SurfaceGlassAdmissionRules
{
    /// <summary>该兑现等级是否被接受（<c>emulated</c> 计入，但调用方必须记降级）。</summary>
    /// <param name="admission">兑现等级。</param>
    public static bool Admits(this SurfaceBackdropAdmission admission)
        => admission is SurfaceBackdropAdmission.Supported or SurfaceBackdropAdmission.Emulated;
}

/// <summary>档位解析的一步（结构化可读：哪个阶段、哪个键、实际值、该键给出的上限）。</summary>
/// <param name="Stage">阶段：<c>declared</c>（声明）/ <c>reach</c>（载体可达）/ <c>degrade</c>（光学项降级，不扣档）。</param>
/// <param name="Key">参与判定的键（如 <c>composition.mode</c> / <c>carrier.backdrop</c> / <c>backdrop.content</c> / <c>declared.tier</c>）。</param>
/// <param name="Actual">该键的实际取值（枚举词 / 档名）。</param>
/// <param name="MaxTier">该键允许的最高档（不构成扣减时 = 声明档）。</param>
public sealed record SurfaceGlassTierStep(string Stage, string Key, string Actual, GlassTier MaxTier);

/// <summary>
/// 档位解析（**唯一求值，单向派生**）：声明档 → 载体可达档 → 有效档。
/// <para>每次选层只算一次；下游（契约 / 合成 / 主题运行期 / 日志）读本记录，禁止各自再推一遍档位。</para>
/// </summary>
/// <param name="DeclaredTier">声明档（材质声明上限，未经任何扣减）。</param>
/// <param name="ReachableTier">载体可达档（合成 /（内容层有像素时的）背景源 / 预算 / 载体兑现取最小；声明不参与）。</param>
/// <param name="EffectiveTier">有效档（= min(声明, 可达)）。</param>
/// <param name="Steps">逐步事实（声明一步 + 每个可达键一步 + 至多一个 <c>degrade</c> 步；时间序 = 判定序）。</param>
public sealed record SurfaceGlassResolution(
    GlassTier DeclaredTier,
    GlassTier ReachableTier,
    GlassTier EffectiveTier,
    IReadOnlyList<SurfaceGlassTierStep> Steps)
{
    /// <summary>
    /// 光学项降级（**唯一账本**）：档位不变，逐项记录「少了哪一项、因为什么」。
    /// <para>空 = 无降级。单码 <c>Reason</c> 只取本账本的首项原因码，**不拼串**（多因歧义字符串不可复算）。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassOpticsDegrade> Degradations { get; init; } =
        Array.Empty<SurfaceGlassOpticsDegrade>();

    /// <summary>本次是否有光学项被摘除。</summary>
    public bool OpticsDegraded => Degradations.Count > 0;

    /// <summary>
    /// 把声明档扣下来的**全部**键（按判定序；空 = 未扣减）。
    /// <para>单码 <see cref="SurfaceGlassSpec.Reason"/> 只表达类别，键与档位只从本清单读——
    /// 只留「第一个键」会把「两个键同时是上限」读成「只有一个原因」。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassTierStep> Limiters
    {
        get
        {
            var list = new List<SurfaceGlassTierStep>(Steps.Count);
            foreach (var step in Steps)
            {
                if (step.Stage == "reach" && step.MaxTier < DeclaredTier) list.Add(step);
            }

            return list;
        }
    }

    /// <summary>
    /// 真正把可达档压在 <see cref="ReachableTier"/> 上的**全部**键（每个键 + 它给出的档）。
    /// <para>并列最小的键全部列出；未扣减（可达 ≥ 声明）⇒ 空。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassTierStep> PinnedBy
    {
        get
        {
            var list = new List<SurfaceGlassTierStep>(Steps.Count);
            if (ReachableTier >= DeclaredTier) return list;
            foreach (var step in Steps)
            {
                if (step.Stage == "reach" && step.MaxTier == ReachableTier) list.Add(step);
            }

            return list;
        }
    }

    /// <summary>
    /// 全部 limiter 的**唯一文本面**：<c>key=actual/tier</c> 按判定序以 <c>+</c> 连接（空 = 未扣减）。
    /// <para>诊断/日志要「每个键 + 各自档位」时读这里，禁止再挑一个键或另拼一份。</para>
    /// </summary>
    public string LimiterText
    {
        get
        {
            var limiters = Limiters;
            if (limiters.Count == 0) return string.Empty;
            var text = string.Empty;
            for (var i = 0; i < limiters.Count; i++)
            {
                if (i > 0) text += "+";
                text += limiters[i].Key + "=" + limiters[i].Actual + "/" + limiters[i].MaxTier;
            }

            return text;
        }
    }
}

/// <summary>
/// 玻璃规格（**选层结论**）：层级由「合成能力 ∩ 预算 ∩ 载体兑现 ∩ 声明上限」取最小（背景源只在内容层有像素时参与）；
/// 内容为空/平坦时档位不降，改由 <see cref="OpticsDegrades"/> 摘掉依赖背板的光学项。
/// <para>参数只描述形态上限，光由 <see cref="SurfaceLightFrame"/> 唯一提供。</para>
/// </summary>
/// <param name="Tier">生效层。</param>
/// <param name="BlurSigma">模糊半径（DIP；0 = 不模糊）。</param>
/// <param name="RefractStrength">折射强度（0..1）。</param>
/// <param name="Dispersion">色散（0..1）。</param>
/// <param name="FresnelStrength">菲涅尔边缘强度（0..1）。</param>
/// <param name="TintArgb">玻璃染色（0xAARRGGBB）。</param>
/// <param name="Fallback">未达层时的降级形态。</param>
/// <param name="Reason">选层原因码（**单码单类**：降级 / <c>tier-clamped:&lt;key&gt;=&lt;actual&gt;</c> / <c>blur-clamped</c>；全量键与各自档位读 <see cref="SurfaceGlassResolution.Limiters"/>/<see cref="SurfaceGlassResolution.PinnedBy"/>/<see cref="SurfaceGlassResolution.LimiterText"/>，预算数值读 <see cref="BlurClamp"/>）。</param>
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

    /// <summary>
    /// 本规格是否真的做背景模糊（有效 σ &gt; 0 且未被内容型降级摘除）。
    /// <para><see cref="Tier"/> 只是「声明 ∩ 可达 ∩ 准入」的**包络**，不代表各项光学都开着：
    /// 单项光学只能按有效值或本属性/<see cref="FeatureActive"/> 判断，**禁止用 <see cref="Tier"/> 比较**。</para>
    /// </summary>
    public bool SupportsBlur => BlurSigma > 0f && !Degraded(OpticsDegrades, SurfaceGlassFeature.Blur);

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

    /// <summary>
    /// 光学项的内容型降级清单（背板内容为空/平坦时摘除的项；档位不变）。
    /// <para>与 <see cref="FeatureGaps"/> 分开：这里没有「档位不够」，只有「本档够但背板没有像素」。
    /// 降级项的发出值已被置 0（见 <see cref="Clamp"/>），本清单用于记账与「少了哪一项」的可读性。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassOpticsDegrade> OpticsDegrades { get; init; } =
        Array.Empty<SurfaceGlassOpticsDegrade>();

    /// <summary>
    /// 逐计算路径的兑现视图（<c>cpu</c> / <c>engine</c> / <c>css</c>）：**同一次选层、同一个档位、按路径分账**。
    /// <para>空 = 未装配兑现表（历史重载）；此时任何路径都不得据此改名或降级。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassDeliveryView> DeliveryViews { get; init; } =
        Array.Empty<SurfaceGlassDeliveryView>();

    /// <summary>
    /// 取某计算路径的兑现视图（未装配 ⇒ <c>null</c>，调用方必须按「未判定」处理，禁当成全兑现）。
    /// </summary>
    /// <param name="compute">计算路径。</param>
    public SurfaceGlassDeliveryView? DeliveryOf(SurfaceGlassCompute compute)
    {
        foreach (var view in DeliveryViews)
        {
            if (view.Compute == compute) return view;
        }

        return null;
    }

    /// <summary>
    /// 本规格在**该计算路径上**的形态（唯一交付读点）：档位不变，只把该路径兑现不了的项置 0。
    /// <para>无摘除项时返回原实例（引擎路径全兑现 ⇒ 零分配）；名字请读 <see cref="DeliveryOf"/> 的 <see cref="SurfaceGlassDeliveryView.Name"/>。</para>
    /// <para>内容型降级仍只在 <see cref="OpticsDegrades"/>（单写者 = <c>Clamp</c>）；载体型事实在 <see cref="DeliveryViews"/>，不越词表值域。</para>
    /// </summary>
    /// <param name="compute">计算路径。</param>
    public SurfaceGlassSpec ForDelivery(SurfaceGlassCompute compute)
    {
        var view = DeliveryOf(compute);
        if (view is null || view.Degraded.Count == 0) return this;

        return this with
        {
            BlurSigma = Drops(view.Degraded, SurfaceGlassFeature.Blur) ? 0f : BlurSigma,
            RefractStrength = Drops(view.Degraded, SurfaceGlassFeature.Refract) ? 0f : RefractStrength,
            Dispersion = Drops(view.Degraded, SurfaceGlassFeature.Dispersion) ? 0f : Dispersion,
            FresnelStrength = Drops(view.Degraded, SurfaceGlassFeature.Fresnel) ? 0f : FresnelStrength,
        };
    }

    /// <summary>该项是否在摘除集合里。</summary>
    /// <param name="features">摘除集合。</param>
    /// <param name="feature">光学项。</param>
    private static bool Drops(IReadOnlyList<SurfaceGlassFeature> features, SurfaceGlassFeature feature)
    {
        foreach (var item in features)
        {
            if (item == feature) return true;
        }

        return false;
    }

    /// <summary>
    /// 该形态参数在本规格里是否真的生效（根档未达 ⇒ false；被档位卡住 ⇒ false；被内容型降级摘除 ⇒ false）。
    /// <para>这是**单项光学门控的唯一入口**：下游不得用 <see cref="Tier"/> 比较推断某一项是否开着 ——
    /// 降级态下 <see cref="Tier"/> 仍可能是 T0..T4，而 Blur/Refract/Dispersion 的有效值已是 0。</para>
    /// </summary>
    /// <param name="feature">形态参数。</param>
    public bool FeatureActive(SurfaceGlassFeature feature)
    {
        if (Tier < GlassTier.T0) return false;
        foreach (var gap in FeatureGaps)
        {
            if (gap.Feature == feature) return false;
        }

        foreach (var degrade in OpticsDegrades)
        {
            if (degrade.Feature == feature) return false;
        }

        return true;
    }

    /// <summary>
    /// 载体对 backdrop 的兑现等级（选层输入之一：<see cref="SurfaceBackdropAdmission.Unsupported"/> 会把有效档扣到未达层）。
    /// <para><see cref="SurfaceBackdropAdmission.Unknown"/> = 未判定，不据此否决（档位链的其他键仍生效）。</para>
    /// </summary>
    public SurfaceBackdropAdmission Admission { get; init; }

    /// <summary>档位解析记录（声明档 → 可达档 → 有效档 + 逐步扣减键）；<c>null</c> = 未走到解析（未声明/未装配）。</summary>
    public SurfaceGlassResolution? Resolution { get; init; }

    /// <summary>
    /// 本次选层使用的背板来源状态（显式四态）。
    /// <para>「进行中 / 未请求」= 可等待：不得据此扣档；调用方应等待而不是降级成不透明面。</para>
    /// </summary>
    public SurfaceSourceState BackdropState { get; init; } = SurfaceSourceState.Unavailable;

    /// <summary>
    /// 帧预算对模糊 σ 的钳制事实（<c>null</c> = 未钳制）。
    /// <para>与档位钳制分开表达：<see cref="Reason"/> 不承载「既有档位钳制又有预算钳制」的复合串。</para>
    /// </summary>
    public SurfaceGlassBlurClamp? BlurClamp { get; init; }

    /// <summary>是否在等待背板来源（未请求 / 进行中，且档位本身已达层）。</summary>
    public bool AwaitingBackdrop => Tier >= GlassTier.T0 && BackdropState.IsWaitable();

    /// <summary>
    /// **唯一放行判据（合成侧）**：本规格下是否允许产出 <c>backdrop</c> 像素。
    /// <para>契约逐槽裁决与本谓词同源（<see cref="SurfaceGlassAdmissionRules.Admits"/>），
    /// 合成侧不再自判「Tier≥T0 ∧ 载体算不算」——那会让同一事实出现两个相反结论。</para>
    /// <para>等待态（<see cref="AwaitingBackdrop"/>）不放行：没有像素时说「放行」就是冒充。</para>
    /// </summary>
    public bool EmitsBackdrop
        => Tier >= GlassTier.T0
           && !AwaitingBackdrop
           && (Admission == SurfaceBackdropAdmission.Unknown || Admission.Admits());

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
    /// 选层（唯一入口，**单次求值 + 单向派生**）：声明档 → 载体可达档 → 有效档，随后按背板内容事实做**光学项降级**。
    /// <para>形态参数必须由声明表给出；未登记形态表的载体走 <see cref="SurfaceGlassLookTable.Empty"/>，
    /// 结果是显式 <c>glass-look-undeclared</c> 降级，而不是一张「碰巧同值」的内置表。</para>
    /// <para>背板内容为空/平坦时，玻璃**不摘整块**：有效档照常由合成 / 预算 / 载体兑现 / 声明决定，
    /// 只摘掉依赖背板像素的光学项（<see cref="SurfaceGlassOpticsDependency.DependsOnBackdrop"/>），
    /// 并把这些项记入 <see cref="SurfaceGlassSpec.OpticsDegrades"/>（<c>backdrop.content</c> 一步）。
    /// 内容事实缺失（<see cref="SurfaceBackdropContent.Unknown"/>）不据此降级，仍由其它键 fail-closed。</para>
    /// </summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="declared">材质声明的层级上限（<c>null</c> = 未声明，与「不可用」区分）。</param>
    /// <param name="budget">帧预算（可空 ⇒ 不参与钳制）。</param>
    /// <param name="look">玻璃形态声明表（<c>null</c> ⇒ 未装配，显式降级）。</param>
    /// <param name="admission">载体对 backdrop 的兑现等级（缺省 <see cref="SurfaceBackdropAdmission.Unknown"/> = 未判定，不据此否决）。</param>
    public static SurfaceGlassSpec Clamp(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget,
        SurfaceGlassLookTable? look,
        SurfaceBackdropAdmission admission = SurfaceBackdropAdmission.Unknown)
    {
        var table = look ?? SurfaceGlassLookTable.Empty;
        if (composition is null)
        {
            return Opaque with { Reason = "composition-missing", Optics = table.Optics, Admission = admission };
        }

        if (declared is null)
        {
            // Unknown ≠ NotApplicable：材质未声明层级不得用 T0 兜底（E-12）。
            return Opaque with { Reason = "glass-undeclared", Optics = table.Optics, Admission = admission };
        }

        var source = backdrop ?? SurfaceBackdropFrame.Unavailable;
        // 来源状态只有一份推导（SurfaceSourceStateRules.Of）：等待态不扣档，只有「不可用」扣到未达层。
        var sourceState = source.State;
        // 内容层事实只有判定点能给（SurfaceBackdropFrame.ContentState / SurfaceTextureFrame.ContentState），
        // 没有默认构造路径：Unknown = 未判定，不降级，仍走 backdrop 键的 fail-closed。
        var content = source.ContentState;
        var contentAbsent = content.IsAbsent();
        var reach = ReachOf(composition, source, budget, declared.Value, admission, contentAbsent);
        var limit = reach.MaxReachable;

        var declaredTier = declared.Value;
        var tier = declaredTier < limit ? declaredTier : limit;
        if (tier < GlassTier.T0)
        {
            // 扣到未达层的键决定原因码：载体不兑现 ≠ 合成/背景源达不到，两类事实不得共用一个词。
            var blocked = reach.LimiterOf(declaredTier);
            // 参数段只放「码/状态词」：不可用才用它的原因码，等待态放状态词（不把瞬态 token 冒充成失败原因）。
            var backdropText = sourceState == SurfaceSourceState.Unavailable
                ? Value(source.Reason)
                : sourceState.ToString();
            var blockedReason = blocked?.Key == "carrier.backdrop"
                ? "carrier-unmet:backdrop"
                : "tier-unavailable:" + Value(composition.Reason) + "/" + backdropText;
            return Opaque with
            {
                Reason = blockedReason,
                Optics = table.Optics,
                Reach = reach,
                Resolution = Resolve(declaredTier, reach, tier),
                Admission = admission,
                BackdropState = sourceState,
            };
        }

        if (!table.TryGet(tier, out _))
        {
            return Opaque with
            {
                Reason = "glass-look-undeclared:" + tier,
                Optics = table.Optics,
                Reach = reach,
                Resolution = Resolve(declaredTier, reach, tier),
                Admission = admission,
                BackdropState = sourceState,
            };
        }

        // 内容型降级：档位不变，只摘掉依赖背板像素、且本档声明值确实非零的项（0 的项不能声称「被摘」）。
        var degradations = DegradesOf(table, tier, content);
        var resolution = Resolve(declaredTier, reach, tier, degradations);

        // Reason 是单码字段：只表达**一类**事实（降级 > 档位钳制），按词表的参数化格式带一个键；
        // 「全部扣减键 + 各自档位」在 Resolution.Limiters / PinnedBy / LimiterText，预算钳制在 BlurClamp。
        // 这里取 PinnedBy 的首项（真正把值压住的那个键），不是「第一个低于声明档的键」。
        var reason = resolution.OpticsDegraded
            ? degradations[0].Reason
            : tier < declaredTier
                ? "tier-clamped:" + PinnedKeyText(resolution)
                : string.Empty;

        var blurSigma = Degraded(degradations, SurfaceGlassFeature.Blur)
            ? 0f
            : table.DeclaredValue(tier, SurfaceGlassFeature.Blur);
        // 预算的模糊上限是 BlurSigma 的唯一钳制点：着色器按本值算模糊占比，超限必须在此降级而不是交给下游。
        // 结果记在独立的 BlurClamp（不写进 Reason 与档位原因混成一句）。
        SurfaceGlassBlurClamp? blurClamp = null;
        if (budget is { MaxBlurSigma: > 0f } && blurSigma > budget.MaxBlurSigma)
        {
            blurClamp = new SurfaceGlassBlurClamp(blurSigma, budget.MaxBlurSigma, budget.MaxBlurSigma);
            blurSigma = budget.MaxBlurSigma;
            if (reason.Length == 0) reason = "blur-clamped";
        }

        return new SurfaceGlassSpec(
            tier,
            blurSigma,
            Degraded(degradations, SurfaceGlassFeature.Refract)
                ? 0f
                : table.DeclaredValue(tier, SurfaceGlassFeature.Refract),
            Degraded(degradations, SurfaceGlassFeature.Dispersion)
                ? 0f
                : table.DeclaredValue(tier, SurfaceGlassFeature.Dispersion),
            // 润边不依赖背板像素：内容型降级不摘它（内阴影在层声明面，本规格不参与）。
            table.DeclaredValue(tier, SurfaceGlassFeature.Fresnel),
            table.TintArgb,
            SurfaceGlassFallback.Opaque,
            reason)
        {
            // 体积光学随选层结论下发（声明值原样；未声明字段保持 null）。
            Optics = table.Optics,
            Reach = reach,
            Resolution = resolution,
            Admission = admission,
            // 来源状态与预算钳制各自成字段：等待态可被下游识别为「等」而不是「降级」。
            BackdropState = sourceState,
            BlurClamp = blurClamp,
            // 档位达不到的参数在这里显式标「不可用」，而不是留一个读出来恒 0 的活开关。
            FeatureGaps = GapsOf(table, tier, reach),
            OpticsDegrades = degradations,
            // 同一档位按计算路径各出一份兑现视图（档位不变；路径不兑现的项在此显式列出）。
            DeliveryViews = DeliveryViewsOf(table, tier),
        };
    }

    /// <summary>内容型降级的判定键（与其它扣减键同形：<c>&lt;域&gt;.&lt;事实&gt;</c>）。</summary>
    private const string ContentKey = "backdrop.content";

    /// <summary>内容型降级的原因码前缀（后缀 = <c>&lt;Key&gt;=&lt;Actual&gt;</c>，逐项同码）。</summary>
    private const string DegradeReason = "glass-optics-degraded:";

    /// <summary>内容为空/平坦时该摘的光学项（依赖背板 ∧ 本档声明值 &gt; 0）。</summary>
    private static IReadOnlyList<SurfaceGlassOpticsDegrade> DegradesOf(
        SurfaceGlassLookTable table, GlassTier tier, SurfaceBackdropContent content)
    {
        if (!content.IsAbsent()) return Array.Empty<SurfaceGlassOpticsDegrade>();

        var actual = content.ToString();
        var reason = DegradeReason + ContentKey + "=" + actual;
        var list = new List<SurfaceGlassOpticsDegrade>(3);
        foreach (var feature in Features)
        {
            if (!feature.DependsOnBackdrop()) continue;
            if (table.DeclaredValue(tier, feature) <= 0f) continue;
            list.Add(new SurfaceGlassOpticsDegrade(feature, ContentKey, actual, reason));
        }

        return list;
    }

    private static bool Degraded(IReadOnlyList<SurfaceGlassOpticsDegrade> degradations, SurfaceGlassFeature feature)
    {
        foreach (var degrade in degradations)
        {
            if (degrade.Feature == feature) return true;
        }

        return false;
    }

    /// <summary>逐计算路径建兑现视图（未装配兑现表 ⇒ 空，旧行为零变化）。</summary>
    private static IReadOnlyList<SurfaceGlassDeliveryView> DeliveryViewsOf(SurfaceGlassLookTable table, GlassTier tier)
    {
        if (!table.Delivery.IsDeclared) return Array.Empty<SurfaceGlassDeliveryView>();

        var views = new List<SurfaceGlassDeliveryView>(SurfaceGlassDeliveryTable.Computes.Length);
        foreach (var compute in SurfaceGlassDeliveryTable.Computes)
        {
            views.Add(DeliveryViewOf(table, tier, compute));
        }

        return views;
    }

    /// <summary>
    /// 单条计算路径的视图（**只看载体能力，不看本帧内容**）：兑现的档位项进 <c>Delivered</c>，不兑现的进 <c>Missing</c>；
    /// 叠加项（Fresnel）不兑现时只进 <c>Degraded</c>，不进集合。
    /// <para>内容型降级是另一本账（<c>backdrop.content</c>），不进名字 —— 否则同一载体的名字会随帧内容抖动，无法对拍。</para>
    /// </summary>
    private static SurfaceGlassDeliveryView DeliveryViewOf(
        SurfaceGlassLookTable table, GlassTier tier, SurfaceGlassCompute compute)
    {
        var delivered = new List<SurfaceGlassFeature>(3);
        var missing = new List<SurfaceGlassFeature>(3);
        var degraded = new List<SurfaceGlassFeature>(4);
        foreach (var feature in Features)
        {
            if (table.DeclaredValue(tier, feature) <= 0f) continue;

            // 档位项 = 依赖背板的三项；叠加项（Fresnel）只记账，不进集合（润边不随背板像素有无变化）。
            var tierItem = feature.DependsOnBackdrop();
            if (table.Delivery.CellOf(compute, feature).Delivers)
            {
                if (tierItem) delivered.Add(feature);
                continue;
            }

            if (tierItem) missing.Add(feature);
            degraded.Add(feature);
        }

        return new SurfaceGlassDeliveryView(compute, OpticsName(compute, tier, delivered), delivered, missing, degraded);
    }

    /// <summary>
    /// 机器可读完整名：<c>T&lt;tier&gt;/&lt;compute&gt;/optics=&lt;a+b+c&gt;</c>（固定序，空集 <c>none</c>）。
    /// <para>算路段是名字的一部分：两条算路同档同集合时像素仍可能不同（GDI 走降采样盒近似、引擎走高斯 σ），
    /// 不写算路就会让「同完整名」被读成「同像素」。</para>
    /// </summary>
    private static string OpticsName(
        SurfaceGlassCompute compute, GlassTier tier, IReadOnlyList<SurfaceGlassFeature> delivered)
    {
        var name = "T" + ((int)tier).ToString(System.Globalization.CultureInfo.InvariantCulture)
                   + "/" + ComputeToken(compute) + "/optics=";
        if (delivered.Count == 0) return name + "none";
        for (var i = 0; i < delivered.Count; i++)
        {
            if (i > 0) name += "+";
            name += SurfaceGlassFeatureText.TokenOf(delivered[i]);
        }

        return name;
    }

    /// <summary>算路段的机器词（与 <c>carrier.compute</c> 的受控值同词：cpu / engine / css）。</summary>
    private static string ComputeToken(SurfaceGlassCompute compute) => compute switch
    {
        SurfaceGlassCompute.Cpu => "cpu",
        SurfaceGlassCompute.Engine => "engine",
        SurfaceGlassCompute.Css => "css",
        _ => throw new ArgumentOutOfRangeException(nameof(compute), compute, null),
    };

    /// <summary>把一次 min 结果摊成结构化记录（声明一步 + 每个可达键一步 + 至多一个降级步）。**禁止在别处再组成第二份结论**。</summary>
    private static SurfaceGlassResolution Resolve(
        GlassTier declared,
        SurfaceGlassReach reach,
        GlassTier effective,
        IReadOnlyList<SurfaceGlassOpticsDegrade>? degradations = null)
    {
        var steps = new List<SurfaceGlassTierStep>(reach.Limits.Count + 1);
        steps.Add(new SurfaceGlassTierStep("declared", "declared.tier", declared.ToString(), declared));
        foreach (var limit in reach.Limits)
        {
            if (limit.Key == "declared.tier") continue;
            steps.Add(new SurfaceGlassTierStep("reach", limit.Key, limit.Actual, limit.MaxTier));
        }

        var ledger = degradations ?? Array.Empty<SurfaceGlassOpticsDegrade>();
        if (ledger.Count > 0)
        {
            // 降级不扣档：MaxTier 保持声明档（与「不构成扣减时 = 声明档」同一条读法）。
            steps.Add(new SurfaceGlassTierStep("degrade", ContentKey, ledger[0].Actual, declared));
        }

        return new SurfaceGlassResolution(declared, reach.MaxReachable, effective, steps)
        {
            Degradations = ledger,
        };
    }

    /// <summary>
    /// 单码 <c>tier-clamped:&lt;key&gt;=&lt;actual&gt;</c> 的键段：取真正压住可达档的首个键
    /// （<see cref="SurfaceGlassResolution.PinnedBy"/>）。全量键与各自档位读 <see cref="SurfaceGlassResolution.LimiterText"/>。
    /// </summary>
    /// <param name="resolution">档位解析记录。</param>
    private static string PinnedKeyText(SurfaceGlassResolution resolution)
    {
        var pinned = resolution.PinnedBy;
        return pinned.Count > 0 ? pinned[0].Key + "=" + pinned[0].Actual : "declared.tier";
    }

    /// <summary>逐键求可达上限（宿主键取最小；声明上限单列）。**唯一的 min 计算点**。</summary>
    private static SurfaceGlassReach ReachOf(
        SurfaceCompositionCapability composition,
        SurfaceBackdropFrame source,
        SurfaceFrameBudget? budget,
        GlassTier declared,
        SurfaceBackdropAdmission admission,
        bool contentAbsent)
    {
        var limits = new List<SurfaceGlassTierLimit>(5)
        {
            new("composition.mode", composition.Mode.ToString(), composition.MaxTier),
        };
        // 背景源只约束「依赖背板像素的光学项」：内容为空/平坦时这些项整体摘除（见 DegradesOf），
        // 该键退出可达链 —— 否则「没有内容」会再次把整块玻璃扣成未达层（即旧的「消失」）。
        if (!contentAbsent)
        {
            // 只有「不可用」给出 Unsupported；等待态（未请求/进行中）= null ⇒ 不构成扣减（= 声明档）。
            var cap = source.MaxTier;
            limits.Add(source.State == SurfaceSourceState.Available
                ? new SurfaceGlassTierLimit("backdrop.kind", source.Kind.ToString(), cap ?? declared)
                : new SurfaceGlassTierLimit("backdrop.state", source.State.ToString(), cap ?? declared));
        }

        if (budget is not null) limits.Add(new("budget.quality", budget.Quality.ToString(), budget.MaxTier));

        // 载体兑现也进同一条 min 链（唯一判据）：不兑现 ⇒ 扣到未达层；兑现/未判定 ⇒ 不构成上限。
        if (admission != SurfaceBackdropAdmission.Unknown)
        {
            limits.Add(new SurfaceGlassTierLimit(
                "carrier.backdrop",
                admission.ToString(),
                admission.Admits() ? declared : GlassTier.Unsupported));
        }

        // 宿主可达 = 合成 /（内容层有像素时的）背景源 / 预算 / 载体兑现取最小；声明上限随后追加，但不参与本 min（它是另一类事实）。
        var max = limits[0].MaxTier;
        for (var i = 1; i < limits.Count; i++)
        {
            if (limits[i].MaxTier < max) max = limits[i].MaxTier;
        }

        limits.Add(new("declared.tier", declared.ToString(), declared));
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

    private static readonly SurfaceGlassFeature[] Features = SurfaceGlassFeatureText.Ordered;

    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) ? "-" : text;
}

/// <summary>
/// 光学项的**固定序与机器词**（唯一映射点）：完整名里的顺序、能力声明的键尾、账本遍历都读这里。
/// <para>顺序 <c>blur → refract → dispersion → fresnel</c> 是名字可排序、可对拍的前提，禁在别处另立一套。</para>
/// </summary>
internal static class SurfaceGlassFeatureText
{
    /// <summary>全部光学项（顺序固定）。</summary>
    public static readonly SurfaceGlassFeature[] Ordered =
    {
        SurfaceGlassFeature.Blur,
        SurfaceGlassFeature.Refract,
        SurfaceGlassFeature.Dispersion,
        SurfaceGlassFeature.Fresnel,
    };

    /// <summary>机器词（小写、无空格；用于完整名与 <c>&lt;channel&gt;_&lt;feature&gt;</c> 键尾）。</summary>
    /// <param name="feature">光学项。</param>
    public static string TokenOf(SurfaceGlassFeature feature) => feature switch
    {
        SurfaceGlassFeature.Blur => "blur",
        SurfaceGlassFeature.Refract => "refract",
        SurfaceGlassFeature.Dispersion => "dispersion",
        _ => "fresnel",
    };
}
