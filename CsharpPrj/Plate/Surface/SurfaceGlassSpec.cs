#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

// 玻璃档的唯一身份已迁入 Ui.Vocabulary（UiGlassTier）；
// 本项目经 VocabularyAliases.cs 做编译期名称绑定（不定义第二类型）。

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
/// 形态参数对背板像素的依赖（**转发访问器**）：唯一字面量在 <see cref="SurfaceGlassParameterRegistry"/>，
/// 本类只提供扩展方法形状，避免调用方各写一份 <c>feature is Blur or Refract or Dispersion</c>。
/// <para>依赖 = 需要「背后像素」才产生可观测结果；染色（<see cref="SurfaceGlassSpec.TintArgb"/>）与
/// 润边（<see cref="SurfaceGlassFeature.Fresnel"/>）不依赖背板，内阴影在层声明面（不在本规格）。</para>
/// </summary>
public static class SurfaceGlassOpticsDependency
{
    /// <summary>该形态参数是否依赖背板像素（读登记表；未登记 ⇒ 抛）。</summary>
    /// <param name="feature">形态参数。</param>
    public static bool DependsOnBackdrop(this SurfaceGlassFeature feature)
        => SurfaceGlassParameterRegistry.DependsOnBackdrop(feature);
}

/// <summary>
/// 「内容态 → 该摘哪些依赖背板像素的光学项」的**唯一策略表**。
/// <para>为什么需要表：旧实现用一个 <c>IsAbsent</c> 二元判断，新增一态必须改多处；且档位 min 链
/// 与光学装配读的是同一个谓词却各写一次，容易出现「档位参与、光学不参与」的分叉。</para>
/// <para>行语义（封闭枚举，逐行可判）：
/// <list type="bullet">
/// <item><c>Present / Unknown</c> ⇒ 不摘（Unknown = 未判定，不得据此降级）；</item>
/// <item><c>LowFrequency</c> ⇒ 只摘折射/色散，保留 blur（页场有可卷积结构，无方向性高频）；</item>
/// <item><c>Empty / Flat</c> ⇒ 全部摘（背板无像素可用）。</item>
/// </list></para>
/// </summary>
public static class SurfaceGlassOpticsPolicy
{
    private static readonly SurfaceGlassFeature[] None = Array.Empty<SurfaceGlassFeature>();

    /// <summary>只摘方向性光学项（折射 / 色散）：模糊仍有输入。</summary>
    private static readonly SurfaceGlassFeature[] Directional = Select(requiresDirectional: true);

    /// <summary>全部依赖背板像素的项（背板无可用像素）。</summary>
    private static readonly SurfaceGlassFeature[] BackdropDependent = Select(requiresDirectional: false);

    /// <summary>
    /// 从两张登记表派生本策略的集合（**禁止再写字面量清单**）：背板依赖读
    /// <see cref="SurfaceGlassParameterRegistry"/>，方向性读 <see cref="SurfaceGlassEffectRules"/>。
    /// </summary>
    /// <param name="requiresDirectional"><c>true</c> ⇒ 只取方向性项；<c>false</c> ⇒ 取全部依赖背板的项。</param>
    private static SurfaceGlassFeature[] Select(bool requiresDirectional)
    {
        var list = new List<SurfaceGlassFeature>(SurfaceGlassParameterRegistry.All.Count);
        foreach (var parameter in SurfaceGlassParameterRegistry.All)
        {
            if (!parameter.DependsOnBackdrop) continue;
            if (requiresDirectional && !SurfaceGlassEffectRules.Of(parameter.Feature).RequiresDirectionalContent)
            {
                continue;
            }

            list.Add(parameter.Feature);
        }

        return list.ToArray();
    }

    /// <summary>该内容态下被停用的形态参数（空 = 全开）。</summary>
    /// <param name="content">内容层状态。</param>
    public static IReadOnlyList<SurfaceGlassFeature> Deactivates(SurfaceBackdropContent content) => content switch
    {
        SurfaceBackdropContent.Empty or SurfaceBackdropContent.Flat => BackdropDependent,
        SurfaceBackdropContent.LowFrequency => Directional,
        _ => None,
    };

    /// <summary>
    /// 该内容态是否仍消费背板像素（= 模糊未被停用）。
    /// <para>背景源是否参与档位 min 链与本谓词同源：否则「低频谱仍要模糊」与「背景源按空内容扣档」会互相矛盾。</para>
    /// </summary>
    /// <param name="content">内容层状态。</param>
    public static bool UsesBackdropPixels(SurfaceBackdropContent content)
    {
        foreach (var feature in Deactivates(content))
        {
            if (feature == SurfaceGlassFeature.Blur) return false;
        }

        return true;
    }

    /// <summary>该形态参数在给定内容态下是否被停用（唯一判定，供降级装配复用）。</summary>
    /// <param name="content">内容层状态。</param>
    /// <param name="feature">形态参数。</param>
    public static bool Deactivates(SurfaceBackdropContent content, SurfaceGlassFeature feature)
    {
        foreach (var disabled in Deactivates(content))
        {
            if (disabled == feature) return true;
        }

        return false;
    }
}

/// <summary>
/// 单个光学项的能力依赖（**声明式表**）：每项自己声明「是否要方向性结构 / 最低质量档」。
/// <para>「是否要背板像素」不在这里：唯一字面量在 <see cref="SurfaceGlassParameterRegistry"/>，
/// 否则同一句事实会有两份声明且只有一份被校验。</para>
/// <para>为什么按项声明：旧模型把「合成通道 / 背板来源 / 画质预算 / 载体准入」压成一个档序再取 min，
/// 任一轴偏低都会误伤与它无关的项；这里每项只读自己声明过的轴，互不牵连。</para>
/// <para>声明值（<c>glass_blur_sigma</c> 等）仍由形态表逐档给出；本表只回答「这一项能不能在该能力下生效」。</para>
/// </summary>
/// <param name="Effect">光学项。</param>
/// <param name="RequiresDirectionalContent">是否要求方向性/高频内容（折射 / 色散；低频谱只够模糊）。</param>
/// <param name="MinimumQuality">该效果允许的最低画质档（预算未声明时不参与）。</param>
public readonly record struct SurfaceGlassEffectRule(
    SurfaceGlassFeature Effect,
    bool RequiresDirectionalContent,
    SurfaceFrameQuality MinimumQuality);

/// <summary>
/// 光学项的能力声明（固定序 = 名字可排序、可对拍的序）。
/// <para>新增效果先在此登记方向性与最低质量；背面像素依赖只登记在
/// <see cref="SurfaceGlassParameterRegistry"/>。规格求值器只遍历本表，不再按档位序数写死门槛。</para>
/// </summary>
public static class SurfaceGlassEffectRules
{
    /// <summary>全部效果（顺序固定，禁在别处另立一套）。</summary>
    public static readonly IReadOnlyList<SurfaceGlassEffectRule> All = Array.AsReadOnly(new[]
    {
        new SurfaceGlassEffectRule(SurfaceGlassFeature.Blur, false, SurfaceFrameQuality.Minimal),
        new SurfaceGlassEffectRule(SurfaceGlassFeature.Refract, true, SurfaceFrameQuality.Balanced),
        new SurfaceGlassEffectRule(SurfaceGlassFeature.Dispersion, true, SurfaceFrameQuality.Full),
        new SurfaceGlassEffectRule(SurfaceGlassFeature.Fresnel, false, SurfaceFrameQuality.Minimal),
    });

    /// <summary>按效果取声明（未登记 = 编程错误，显式抛出而不是静默给 0）。</summary>
    /// <param name="effect">光学项。</param>
    public static SurfaceGlassEffectRule Of(SurfaceGlassFeature effect)
    {
        foreach (var rule in All)
        {
            if (rule.Effect == effect) return rule;
        }

        throw new ArgumentOutOfRangeException(nameof(effect), effect, "glass-effect-unregistered");
    }
}

/// <summary>
/// 单个光学项在本次选层下的**独立结论**：是否生效、自己的生效档、生效值、被哪个轴卡住。
/// <para>下游只读本记录或 <see cref="SurfaceGlassSpec.EffectActive"/>，不得再用 <see cref="SurfaceGlassSpec.Tier"/>
/// 比较推断某一项是否开着——各项的生效档可以不同。</para>
/// </summary>
/// <param name="Effect">光学项。</param>
/// <param name="Active">本项是否生效（已扣除能力 / 最低质量 / 背板内容 / 声明值）。</param>
/// <param name="Tier">本项自己的生效档（不一定等于规格档）。</param>
/// <param name="Value">生效值（未生效 = 0）。</param>
/// <param name="LimiterKey">卡住本项的键（生效时为空串）。</param>
/// <param name="LimiterActual">该键的实际取值。</param>
public readonly record struct SurfaceGlassEffectState(
    SurfaceGlassFeature Effect,
    bool Active,
    GlassTier Tier,
    float Value,
    string LimiterKey,
    string LimiterActual);

/// <summary>参与选层钳制的单个键（键名 / 实际取值 / 该取值可达的档上限）。</summary>
/// <param name="Key">键（如 <c>budget.quality</c> / <c>backdrop.kind</c> / <c>backdrop.state</c> / <c>composition.mode</c> / <c>declared.tier</c>）。</param>
/// <param name="Actual">实际取值（枚举词 / 档名）。</param>
/// <param name="MaxTier">该取值可达的玻璃档上限。</param>
public sealed record SurfaceGlassTierLimit(string Key, string Actual, GlassTier MaxTier);

/// <summary>
/// 选层的**能力包络事实**：档不是「夹死就恒 0」，而是逐键可复算。
/// <para><see cref="MaxReachable"/> 只由能力轴（合成 / 预算 / 载体兑现）与「可用背板种类」取最小；
/// 背板状态为「不可用」时不再把包络扣到未达层——那只会摘除依赖背板的项（见 <see cref="SurfaceGlassEffectState"/>）。</para>
/// </summary>
/// <param name="MaxReachable">宿主当前可达的能力包络档（声明不参与）。</param>
/// <param name="Limits">全部参与判定的键（含声明上限；<c>backdrop.state</c> 只作事实记录，不构成扣减）。</param>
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

/// <summary>
/// 光学项的**背板型摘除**（能力包络不变，只摘掉依赖背板像素的参数）。
/// <para>与 <see cref="SurfaceGlassFeatureGap"/> 是两类事实：Gap = 能力轴达不到该参数的门槛；
/// 本记录 = 能力够、但背板内容为空/平坦或来源暂不可用，参数被主动摘除。二者不得合并成同一个清单。</para>
/// </summary>
/// <param name="Feature">被摘的光学项。</param>
/// <param name="Key">判定键（<c>backdrop.content</c> / <c>backdrop.state</c>）。</param>
/// <param name="Actual">实际取值（<c>Empty</c> / <c>Flat</c> / <c>LowFrequency</c> / <c>Unavailable</c>）。</param>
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
    IReadOnlyList<SurfaceGlassFeature> Degraded)
{
    /// <summary>算路段：无卡产像素（没有可兑现的算路）。</summary>
    public const string ComputeNone = "none";

    /// <summary>算路段：CPU 路径。</summary>
    public const string ComputeCpu = "cpu";

    /// <summary>算路段：引擎路径。</summary>
    public const string ComputeEngine = "engine";

    /// <summary>算路段：同一帧里两条算路都出了像素（取共同兑现项）。</summary>
    public const string ComputeMixed = "mixed";

    /// <summary>光学段：该算路的兑现表缺失（未判定 ≠ 全兑现）。</summary>
    public const string OpticsUnknown = "unknown";

    /// <summary>光学段：空集。</summary>
    public const string OpticsNone = "none";

    /// <summary>档位段的机器词（<c>T&lt;n&gt;</c>；未达层写 <c>unsupported</c>）。</summary>
    /// <param name="tier">玻璃档。</param>
    public static string TierToken(GlassTier tier)
        => SurfaceTierCompat.IsSupported(tier)
            ? "T" + ((int)tier).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "unsupported";

    /// <summary>
    /// 完整名的**唯一格式函数**：<c>&lt;T档&gt;/&lt;算路&gt;/optics=&lt;光学段&gt;</c>。
    /// <para>合成器（跨卡交集）与本记录（单算路）共用它：否则同一事实会出现两套拼接、格式漂移后才能发现。</para>
    /// </summary>
    /// <param name="tier">玻璃档。</param>
    /// <param name="computeToken">算路段（<see cref="ComputeCpu"/> / <see cref="ComputeEngine"/> / <see cref="ComputeMixed"/> / <see cref="ComputeNone"/>）。</param>
    /// <param name="opticsToken">光学段（<see cref="OpticsTextOf"/> 或 <see cref="OpticsUnknown"/>）。</param>
    public static string FormatName(GlassTier tier, string computeToken, string opticsToken)
        => TierToken(tier) + "/" + computeToken + "/optics=" + opticsToken;

    /// <summary>光学集合的机器词（固定序 blur→refract→dispersion，<c>+</c> 连接；空集 <see cref="OpticsNone"/>）。</summary>
    /// <param name="delivered">已兑现项。</param>
    public static string OpticsTextOf(IReadOnlyList<SurfaceGlassFeature> delivered)
    {
        if (delivered.Count == 0) return OpticsNone;

        var text = string.Empty;
        foreach (var feature in SurfaceGlassFeatureText.Ordered)
        {
            if (!Contains(delivered, feature)) continue;
            if (text.Length > 0) text += "+";
            text += SurfaceGlassFeatureText.TokenOf(feature);
        }

        return text.Length == 0 ? OpticsNone : text;
    }

    private static bool Contains(IReadOnlyList<SurfaceGlassFeature> features, SurfaceGlassFeature feature)
    {
        for (var i = 0; i < features.Count; i++)
        {
            if (features[i] == feature) return true;
        }

        return false;
    }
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

// 载体兑现等级的唯一身份已迁入 Ui.Vocabulary（UiCapabilityLevel）；
// 兑现判据同步收敛为 UiCapabilityRules.Admits（唯一实现）。

/// <summary>档位解析的一步（结构化可读：哪个阶段、哪个键、实际值、该键给出的上限）。</summary>
/// <param name="Stage">阶段：<c>declared</c>（声明）/ <c>reach</c>（载体可达）/ <c>degrade</c>（光学项降级，不扣档）。</param>
/// <param name="Key">参与判定的键（如 <c>composition.mode</c> / <c>carrier.backdrop</c> / <c>backdrop.content</c> / <c>declared.tier</c>）。</param>
/// <param name="Actual">该键的实际取值（枚举词 / 档名）。</param>
/// <param name="MaxTier">该键允许的最高档（不构成扣减时 = 声明档）。</param>
public sealed record SurfaceGlassTierStep(string Stage, string Key, string Actual, GlassTier MaxTier);

/// <summary>
/// 档位解析（**唯一求值，单向派生**）：声明档 → 载体可达档 → 有效档。
/// <para>每次选层只算一次；本记录是档位链的唯一结构化来源，文本面由 <see cref="SurfaceGlassSpec.Describe"/>
/// 从 <see cref="Steps"/> 投影进 <see cref="SurfaceGlassSpec.Reason"/>（不另存第二份链）。</para>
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
    /// <para>空 = 无降级。降级发生时 <c>Reason</c> 只取本账本的首项码，不把多项降级拼成一串（多因歧义不可复算）。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassOpticsDegrade> Degradations { get; init; } =
        Array.Empty<SurfaceGlassOpticsDegrade>();

    /// <summary>本次是否有光学项被摘除。</summary>
    public bool OpticsDegraded => Degradations.Count > 0;
}

/// <summary>
/// 档位结论（**唯一判定点**）：声明 ∩ 可达 → 生效档 + 原因 + 结构化链。
/// <para><see cref="SurfaceGlassSpec.Describe"/> 与 <c>SurfaceTierReach</c> 都只认本记录逐字段；
/// 禁在别处再算一次 min，也禁在别处再判「未声明 / 合成缺失 / 未达层 / 形态表缺档」。</para>
/// <para><see cref="Gated"/> = 本条结论已经决定「不做光学装配」（四条早退分支）。</para>
/// </summary>
/// <param name="Tier">生效档（<see cref="GlassTier.Unsupported"/> = 未达层）。</param>
/// <param name="Reason">判定原因码（未降级 = 空串）。</param>
/// <param name="Reach">可达性事实（四条早退分支里的前两条为 null = 无法判定）。</param>
/// <param name="Resolution">档位链（结构化；与 <see cref="Reach"/> 同次判定产出）。</param>
/// <param name="SourceState">背景源状态（早退分支为默认值）。</param>
/// <param name="Source">背景源（早退分支为 null）。</param>
/// <param name="DeclaredTier">声明档（早退分支为 <see cref="GlassTier.Unsupported"/>）。</param>
/// <param name="Gated">是否已由判定段决定不入光学装配。</param>
public readonly record struct SurfaceGlassTierOutcome(
    GlassTier Tier,
    string Reason,
    SurfaceGlassReach? Reach,
    SurfaceGlassResolution? Resolution,
    SurfaceSourceState SourceState,
    SurfaceBackdropFrame? Source,
    GlassTier DeclaredTier,
    bool Gated)
{
    /// <summary>
    /// 逐效果独立结论（非 Gated 时有值；Gated = 空）。判定段一次产出，装配段直接消费，
    /// 避免 <see cref="SurfaceGlassSpec.Describe"/> 再算一遍而出现两份结论。
    /// </summary>
    public IReadOnlyList<SurfaceGlassEffectState> Effects { get; init; } =
        Array.Empty<SurfaceGlassEffectState>();
}

/// <summary>
/// 玻璃规格（**选层结论**）：每个光学项按自己的声明独立读取「合成 / 背板来源 / 画质预算 / 载体准入」四类事实，
/// 逐项得出自己的生效档与值；<see cref="Tier"/> 只是这些结论的兼容包络，不再承担单项判定。
/// <para>背板暂时不可用/内容为空时，规格**不降成 Opaque**：只摘依赖背板像素的项（记入
/// <see cref="OpticsDegrades"/>），染色与润边保留。参数只描述形态上限，光由 <see cref="SurfaceLightFrame"/> 唯一提供。</para>
/// </summary>
/// <param name="Tier">能力包络档（兼容投影；单项判定请用 <see cref="EffectActive"/>）。</param>
/// <param name="BlurSigma">模糊半径（DIP；0 = 不模糊）。</param>
/// <param name="RefractStrength">折射强度（0..1）。</param>
/// <param name="Dispersion">色散（0..1）。</param>
/// <param name="FresnelStrength">菲涅尔边缘强度（0..1）。</param>
/// <param name="TintArgb">玻璃染色（0xAARRGGBB）。</param>
/// <param name="Fallback">未达层时的降级形态。</param>
/// <param name="Reason">
/// 选层原因（**单字段可复算**，空 = 未降级/未钳制）：光学降级码 <c>glass-optics-degraded:&lt;key&gt;=&lt;actual&gt;</c> ∨
/// 档位钳制链 <c>tier-clamped:&lt;键=取值/上限&gt;+…-&gt;&lt;生效档&gt;</c>（每个参与 min 的键 + 各自上限 + 最终选中者）∨
/// 预算钳制 <c>blur-clamped:&lt;声明σ&gt;-&gt;&lt;下发σ&gt;</c>；档位与模糊同时被钳时以 <c>|</c> 并列，两类事实都不丢。
/// </param>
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
    /// 逐效果独立结论（**单项门控的唯一数据来源**；空 = 旧路径/不透明规格，按兼容逻辑回退）。
    /// <para>每一项有自己的生效档：例如页内来源下模糊可为 T0、菲涅尔可为 T2；
    /// 不存在「一个档序代表所有项」的隐含假设。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassEffectState> Effects { get; init; } = Array.Empty<SurfaceGlassEffectState>();

    /// <summary>
    /// 交付变换前的逐效果结论（canonical 源）。<see cref="ForDelivery"/> 每次都从本表重建，
    /// 连续调用不同算路时不会把上一算路的否定残留下来。空 = 尚未做过交付变换（此时 canonical 即 <see cref="Effects"/>）。
    /// </summary>
    internal IReadOnlyList<SurfaceGlassEffectState> SourceEffects { get; init; } =
        Array.Empty<SurfaceGlassEffectState>();

    /// <summary>取某项的独立结论（未登记/旧规格 ⇒ null）。</summary>
    /// <param name="feature">光学项。</param>
    public SurfaceGlassEffectState? EffectOf(SurfaceGlassFeature feature)
    {
        foreach (var state in Effects)
        {
            if (state.Effect == feature) return state;
        }

        return null;
    }

    /// <summary>
    /// 本规格是否真的做背景模糊（有效 σ &gt; 0 且该效果自身生效）。
    /// <para><see cref="Tier"/> 只是能力的**包络**，不代表各项光学都开着：
    /// 单项光学只能按有效值、本属性或 <see cref="EffectActive"/> 判断，**禁止用 <see cref="Tier"/> 比较**。</para>
    /// </summary>
    public bool SupportsBlur => BlurSigma > 0f && EffectActive(SurfaceGlassFeature.Blur);

    /// <summary>
    /// 本规格是否已被材质声明显式关闭背板采样（<see cref="WithoutBackdrop"/> 产出）。
    /// <para>这是「材质自己说不采背板」，不是「载体达不到」：<see cref="Admission"/> 仍保留原事实。</para>
    /// </summary>
    public bool BackdropSuppressed { get; init; }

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
    /// 降级项的发出值已被置 0（见 <see cref="Describe"/>），本清单用于记账与「少了哪一项」的可读性。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassOpticsDegrade> OpticsDegrades { get; init; } =
        Array.Empty<SurfaceGlassOpticsDegrade>();

    /// <summary>
    /// 本次选层读到的内容层状态（**结构化事实**，与 <see cref="SurfaceGlassOpticsDegrade"/> 的文本码同源）。
    /// <para>日志/健康行读本字段，不再靠解析 <see cref="Reason"/> 字符串：字符串是给人看的，字段是给判据用的。</para>
    /// </summary>
    public SurfaceBackdropContent BackdropContent { get; init; } = SurfaceBackdropContent.Unknown;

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

        // 始终从 canonical 表重建：Effects 可能已带上一算路的 carrier.compute 否定，
        // 在它之上再摘会让「本算路能兑现」的项永久失效。
        var source = SourceEffects.Count > 0 ? SourceEffects : Effects;
        var computeToken = ComputeToken(compute);
        return this with
        {
            BlurSigma = Drops(view.Degraded, SurfaceGlassFeature.Blur) ? 0f : BlurSigma,
            RefractStrength = Drops(view.Degraded, SurfaceGlassFeature.Refract) ? 0f : RefractStrength,
            Dispersion = Drops(view.Degraded, SurfaceGlassFeature.Dispersion) ? 0f : Dispersion,
            FresnelStrength = Drops(view.Degraded, SurfaceGlassFeature.Fresnel) ? 0f : FresnelStrength,
            // 兑现视图是逐算路事实：本算路交不出的项必须同时从逐效果表里标死，
            // 否则 EffectActive 会给出与有效值相反的结论（同一个问题的两个答案）。
            Effects = MapEffects(source, state => Drops(view.Degraded, state.Effect)
                ? state with
                {
                    Active = false,
                    Value = 0f,
                    LimiterKey = "carrier.compute",
                    LimiterActual = computeToken,
                }
                : state),
            SourceEffects = source,
        };
    }

    /// <summary>逐效果映射（空表原样返回，避免旧路径分配）。</summary>
    private static IReadOnlyList<SurfaceGlassEffectState> MapEffects(
        IReadOnlyList<SurfaceGlassEffectState> source,
        Func<SurfaceGlassEffectState, SurfaceGlassEffectState> map)
    {
        if (source.Count == 0) return source;

        var mapped = new SurfaceGlassEffectState[source.Count];
        for (var i = 0; i < source.Count; i++) mapped[i] = map(source[i]);
        return mapped;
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
    /// **单项光学门控的唯一判定谓词**：该效果在本规格/本算路上是否真的生效。
    /// <para>结论只来自 <see cref="Effects"/>（能力轴各自判定后的逐项结果）；旧规格（无效果表）才回退到
    /// 「档位 + gap + degrade」的兼容判断。下游不得再用 <see cref="Tier"/> 比较推断某一项是否开着。</para>
    /// <para><see cref="ForDelivery"/> 会把该算路兑现不了的项标成不生效，因此本谓词是**路径感知**的。</para>
    /// </summary>
    /// <param name="feature">形态参数。</param>
    public bool EffectActive(SurfaceGlassFeature feature)
    {
        if (Effects.Count > 0)
        {
            foreach (var state in Effects)
            {
                if (state.Effect == feature) return state.Active;
            }

            return false;
        }

        // 兼容旧规格（Opaque / 外部 with 复制）：没有逐效果表时沿用「档位 + 清单」判定。
        if (!SurfaceTierCompat.IsSupported(Tier)) return false;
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
    /// <see cref="EffectActive"/> 的兼容别名（旧调用点不需要改名）。
    /// </summary>
    /// <param name="feature">形态参数。</param>
    public bool FeatureActive(SurfaceGlassFeature feature) => EffectActive(feature);

    /// <summary>
    /// 本规格是否存在任何**依赖背板像素**且已生效的项（模糊 / 折射 / 色散）。
    /// <para>无背板时这些项被逐项摘除，本属性为 false；但染色与润边仍在规格里，
    /// 因此规格仍是「玻璃面」而不是 <see cref="Opaque"/>。</para>
    /// </summary>
    public bool HasBackdropOptics
    {
        get
        {
            foreach (var state in Effects)
            {
                if (state.Active && state.Effect.DependsOnBackdrop()) return true;
            }

            return false;
        }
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

    /// <summary>是否在等待背板来源（未请求 / 进行中，且档位本身已达层）。</summary>
    public bool AwaitingBackdrop => SurfaceTierCompat.IsSupported(Tier) && BackdropState.IsWaitable();

    /// <summary>
    /// **唯一放行判据（合成侧）**：本规格下是否允许产出 <c>backdrop</c> 像素。
    /// <para>契约逐槽裁决与本谓词同源（<see cref="SurfaceGlassAdmissionRules.Admits"/>），
    /// 合成侧不再自判「Tier≥T0 ∧ 载体算不算」——那会让同一事实出现两个相反结论。</para>
    /// <para>等待态（<see cref="AwaitingBackdrop"/>）不放行：没有像素时说「放行」就是冒充。</para>
    /// </summary>
    public bool EmitsBackdrop
        => !BackdropSuppressed
           && !AwaitingBackdrop
           && (Admission == SurfaceBackdropAdmission.Unknown || Admission.Admits())
           && (Effects.Count > 0
               ? HasBackdropOptics
               : BlurSigma > 0f || RefractStrength > 0f || Dispersion > 0f);

    /// <summary>
    /// **是否仍是一块玻璃面**（与「是否产出背板像素」正交的事实）。
    /// <para>内容为空/平坦、来源不可用时 <see cref="EmitsBackdrop"/> 为 false，但染色与润边仍生效 ⇒ 玻璃仍需画；
    /// 只有未达层/不可渲染（<see cref="SurfaceGlassFallback.Unsupported"/>）才是「不是玻璃」。</para>
    /// <para><b>禁用 <see cref="EmitsBackdrop"/> 判断「要不要画」</b>：那会把「本帧不需要背板像素」误读成「玻璃消失」。</para>
    /// </summary>
    public bool IsGlass
        => Fallback != SurfaceGlassFallback.Unsupported
           && SurfaceTierCompat.IsSupported(Tier);

    /// <summary>
    /// 材质声明的「不要背板」形态（**唯一降级实现**）：保留本材质的染色/润边/内阴影等声明项，
    /// 只关闭依赖背板像素的项（blur/refract/dispersion），并记录 <paramref name="fallbackKey"/> 作为来因。
    /// <para>这不是全局 Opaque：档位、染色、润边、体积光学都保留；实心感来自「不采背板 + 本材质底色」，
    /// 而不是另一张写死的不透明规格。</para>
    /// <para><paramref name="fallbackKey"/> 唯一来源 = 材质声明的 <c>fallback</c>（缺省 <c>flat</c>）；
    /// 缺失应由声明门禁拦截，本方法不猜材质层栈。</para>
    /// </summary>
    /// <param name="fallbackKey">材质声明的回退材质/形态键（如 <c>flat</c>）。</param>
    /// <param name="reason">槽级原因码（空 ⇒ 用 <c>material-fallback:&lt;key&gt;</c>）。</param>
    public SurfaceGlassSpec WithoutBackdrop(string fallbackKey, string reason)
    {
        var key = string.IsNullOrWhiteSpace(fallbackKey) ? "flat" : fallbackKey.Trim();
        var sourceEffects = SourceEffects.Count > 0 ? SourceEffects : Effects;
        // 只摘「当前生效且依赖背板像素」的项：inactive 项已被别的轴卡住（backdrop.kind / budget.quality …），
        // 它的 limiter 是真相，不能被回退原因覆盖。
        var effects = MapEffects(sourceEffects, state =>
            state.Active && state.Effect.DependsOnBackdrop()
                ? state with
                {
                    Active = false,
                    Value = 0f,
                    LimiterKey = FallbackKey,
                    LimiterActual = key,
                }
                : state);

        IReadOnlyList<SurfaceGlassOpticsDegrade> ledger;
        if (effects.Count > 0)
        {
            // 账本从新结论统一重建（内容/来源型 + 本次回退型）：不再在旧账本上「有则跳过、无则追加」，
            // 否则同一项会在 Effects 与 OpticsDegrades 里各留一个不同原因。
            ledger = DegradesOf(effects);
        }
        else
        {
            // 旧规格（无逐效果表）：按生效值补账，行为与旧实现一致。
            var legacy = new List<SurfaceGlassOpticsDegrade>(3);
            if (BlurSigma > 0f)
            {
                legacy.Add(new SurfaceGlassOpticsDegrade(
                    SurfaceGlassFeature.Blur, FallbackKey, key, FallbackReason + key));
            }

            if (RefractStrength > 0f)
            {
                legacy.Add(new SurfaceGlassOpticsDegrade(
                    SurfaceGlassFeature.Refract, FallbackKey, key, FallbackReason + key));
            }

            if (Dispersion > 0f)
            {
                legacy.Add(new SurfaceGlassOpticsDegrade(
                    SurfaceGlassFeature.Dispersion, FallbackKey, key, FallbackReason + key));
            }

            ledger = legacy.Count == 0
                ? Array.Empty<SurfaceGlassOpticsDegrade>()
                : (IReadOnlyList<SurfaceGlassOpticsDegrade>)legacy;
        }

        var reasonText = string.IsNullOrEmpty(reason) ? FallbackReason + key : reason;
        // 规格层已有更具体的摘除原因（如 backdrop.state=Unavailable）时保留它：
        // 槽级通用码（glass-unsupported）不应把「为什么摘」的证据覆盖掉。
        if (!string.IsNullOrEmpty(Reason) && Reason.StartsWith(DegradeReason, StringComparison.Ordinal))
        {
            reasonText = Reason;
        }

        return this with
        {
            BlurSigma = 0f,
            RefractStrength = 0f,
            Dispersion = 0f,
            Fallback = FallbackOf(key),
            Reason = reasonText,
            BackdropSuppressed = true,
            BackdropState = SurfaceSourceState.Unavailable,
            OpticsDegrades = ledger,
            // 差距表从新结论重建：inactive 项的原原因未变 ⇒ 保留；被回退接管的项不进差距。
            FeatureGaps = effects.Count > 0 ? RebuildGaps(FeatureGaps, effects) : FeatureGaps,
            // 兑现视图描述的是「原声明在算路上兑不兑现」；本规格已不采背板，保留会让读者读到相反结论。
            DeliveryViews = Array.Empty<SurfaceGlassDeliveryView>(),
            // 无背板 = 逐项摘光学，而不是把整块面降成 Opaque：染色与润边仍保留。
            Effects = effects,
            SourceEffects = effects,
        };
    }

    /// <summary>材质回退的判定键（与其它扣减键同形）。</summary>
    public const string FallbackKey = "material.fallback";

    /// <summary>材质回退原因码前缀。</summary>
    public const string FallbackReason = "material-fallback:";

    /// <summary>回退键 → 显式降级形态（只做词映射，不猜层栈）。</summary>
    private static SurfaceGlassFallback FallbackOf(string key) => key.ToLowerInvariant() switch
    {
        "opaque" => SurfaceGlassFallback.Opaque,
        "unsupported" => SurfaceGlassFallback.Unsupported,
        _ => SurfaceGlassFallback.Emulated,
    };

    /// <summary>
    /// 选层（唯一入口，**单次求值 + 单向派生**）：逐效果读取能力轴 → 各自得出生效档/值；
    /// 背板来源不可用或内容为空时只摘依赖背板像素的项，**不把整块玻璃降成 Opaque**。
    /// <para>形态参数必须由声明表给出；未登记形态表的载体走 <see cref="SurfaceGlassLookTable.Empty"/>，
    /// 结果是显式 <c>glass-look-undeclared</c> 降级，而不是一张「碰巧同值」的内置表。</para>
    /// <para>内容事实缺失（<see cref="SurfaceBackdropContent.Unknown"/>）不据此降级；来源等待态也不扣档，
    /// 只有真正「不可用」才摘背板型项（见 <see cref="SurfaceGlassEffectState"/>）。</para>
    /// </summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="declared">材质声明的层级上限（<c>null</c> = 未声明，与「不可用」区分）。</param>
    /// <param name="budget">帧预算（可空 ⇒ 不参与钳制）。</param>
    /// <param name="look">玻璃形态声明表（<c>null</c> ⇒ 未装配，显式降级）。</param>
    /// <param name="admission">载体对 backdrop 的兑现等级（缺省 <see cref="SurfaceBackdropAdmission.Unknown"/> = 未判定，不据此否决）。</param>
    public static SurfaceGlassSpec Describe(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget,
        SurfaceGlassLookTable? look,
        SurfaceBackdropAdmission admission = SurfaceBackdropAdmission.Unknown)
    {
        var table = look ?? SurfaceGlassLookTable.Empty;
        // 判定段只有一处（TierOf）：本方法只做逐效果装配，不再自行算一次全局 min。
        var outcome = TierOf(composition, backdrop, declared, budget, table, admission);
        if (outcome.Gated)
        {
            return Opaque with
            {
                Reason = outcome.Reason,
                Optics = table.Optics,
                Reach = outcome.Reach,
                Resolution = outcome.Resolution,
                Admission = admission,
                BackdropState = outcome.SourceState,
                BackdropContent = outcome.Source?.ContentState ?? SurfaceBackdropContent.Unknown,
            };
        }

        // 内容层事实只有判定点能给（SurfaceBackdropFrame.ContentState / SurfaceTextureFrame.ContentState），
        // 没有默认构造路径：Unknown = 未判定，不降级，仍走逐效果能力判定。
        var content = outcome.Source!.ContentState;
        var sourceState = outcome.SourceState;
        var reach = outcome.Reach!;
        var declaredTier = outcome.DeclaredTier;
        var tier = outcome.Tier;
        var effects = outcome.Effects;

        // 光学摘除账本：来自逐效果结论里「被内容/来源卡住」的项（档位本身不降）。
        var degradations = DegradesOf(effects);
        var resolution = Resolve(declaredTier, reach, tier, degradations);

        // Reason 是**可复算的单字段**：光学摘除优先（单码）；否则档位包络被钳时写可达链。
        var reason = resolution.OpticsDegraded
            ? degradations[0].Reason
            : tier < declaredTier
                ? "tier-clamped:" + ReachChainOf(resolution, tier)
                : string.Empty;

        var blurSigma = ValueOf(effects, SurfaceGlassFeature.Blur);
        // 预算的模糊上限是 BlurSigma 的唯一钳制点：着色器按本值算模糊占比，超限必须在此降级而不是交给下游。
        if (budget is { MaxBlurSigma: > 0f } && blurSigma > budget.MaxBlurSigma)
        {
            var clampedText = "blur-clamped:" + SigmaText(blurSigma) + "->" + SigmaText(budget.MaxBlurSigma);
            blurSigma = budget.MaxBlurSigma;
            reason = reason.Length == 0 ? clampedText : reason + "|" + clampedText;
        }

        var hasBackdropOptics = false;
        foreach (var state in effects)
        {
            if (!state.Active || !state.Effect.DependsOnBackdrop()) continue;
            hasBackdropOptics = true;
            break;
        }

        return new SurfaceGlassSpec(
            tier,
            blurSigma,
            ValueOf(effects, SurfaceGlassFeature.Refract),
            ValueOf(effects, SurfaceGlassFeature.Dispersion),
            // 润边不依赖背板像素：任何背板型摘除都不摘它（内阴影在层声明面，本规格不参与）。
            ValueOf(effects, SurfaceGlassFeature.Fresnel),
            table.TintArgb,
            // 有背板型光学 ⇒ 失败可回退不透明；只有染色/润边 ⇒ 回退近似而不是 Opaque。
            hasBackdropOptics ? SurfaceGlassFallback.Opaque : SurfaceGlassFallback.Emulated,
            reason)
        {
            // 体积光学随选层结论下发（声明值原样；未声明字段保持 null）。
            Optics = table.Optics,
            Reach = reach,
            Resolution = resolution,
            Admission = admission,
            // 来源状态各自成字段：等待态可被下游识别为「等」而不是「降级」。
            BackdropState = sourceState,
            // 能力轴达不到的效果在这里显式标「不可用」，而不是留一个读出来恒 0 的活开关。
            FeatureGaps = GapsOf(table, effects),
            OpticsDegrades = degradations,
            // 同一次选层按计算路径各出一份兑现视图（各效果的生效档可以不同）。
            DeliveryViews = DeliveryViewsOf(table, tier, effects),
            // 内容态以结构化字段下发：文本码只用于 Reason，判据读本字段。
            BackdropContent = content,
            // 逐效果结论：下游的唯一单项判定依据。
            Effects = effects,
        };
    }

    /// <summary>
    /// 能力判定段（**唯一实现**）：硬门（合成/声明/预算/准入缺失）+ 逐效果独立求值 + 形态表覆盖检查。
    /// <para>本方法只产「包络档/原因/链/逐效果结论」，不取光学参数、不拼规格；<see cref="Describe"/> 与
    /// <c>SurfaceTierReach.Of</c> 都只转发到这里（禁任何第二处全局 min 或第二处「未声明」判断）。</para>
    /// </summary>
    /// <param name="composition">宿主合成能力（null ⇒ 早退 <c>composition-missing</c>）。</param>
    /// <param name="backdrop">背后内容源（null ⇒ 视为不可用；只摘背板型项，不降整块）。</param>
    /// <param name="declared">材质声明的层级上限（null ⇒ 早退 <c>glass-undeclared</c>，不得落成 T0）。</param>
    /// <param name="budget">帧预算（null ⇒ 不参与钳制）。</param>
    /// <param name="look">玻璃形态声明表（null ⇒ 空表 ⇒ 形态缺档早退）。</param>
    /// <param name="admission">载体准入（Unknown ⇒ 不构成判据键）。</param>
    public static SurfaceGlassTierOutcome TierOf(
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
            return new SurfaceGlassTierOutcome(
                GlassTier.Unsupported, "composition-missing", null, null, default, null, GlassTier.Unsupported, true);
        }

        if (declared is null)
        {
            // Unknown ≠ NotApplicable：材质未声明层级不得用 T0 兜底（E-12）。
            return new SurfaceGlassTierOutcome(
                GlassTier.Unsupported, "glass-undeclared", null, null, default, null, GlassTier.Unsupported, true);
        }

        var source = backdrop ?? SurfaceBackdropFrame.Unavailable;
        // 来源状态只有一份推导（SurfaceSourceStateRules.Of）：等待态不扣档，不可用只摘背板型光学项。
        var sourceState = source.State;
        // 背景源是否参与可达链 = 该内容态是否仍消费背板像素（策略表单源；低频谱仍要 blur ⇒ 参与）。
        var contentAbsent = !SurfaceGlassOpticsPolicy.UsesBackdropPixels(source.ContentState);
        var declaredTier = declared.Value;

        // 硬门只保留「能力本身不可用」：合成 / 声明 / 预算缺失仍 fail-closed。
        // 背板瞬态不可用不再进硬门——它只摘依赖背板的项，不动染色/润边（见 EvaluateEffects）。
        // 逐轴判定：原因码必须说出真正失败的那条轴，否则「声明写错」会被追成「宿主不支持」。
        if (!SurfaceTierCompat.IsSupported(composition.MaxTier))
        {
            return HardGate(
                "tier-unavailable:composition=" + Value(composition.Reason) + "/" + BackdropTextOf(source, sourceState));
        }

        if (!SurfaceTierCompat.IsSupported(declaredTier))
        {
            return HardGate(
                "tier-unavailable:declared=" + declaredTier + "/" + BackdropTextOf(source, sourceState));
        }

        if (budget is not null && !SurfaceTierCompat.IsSupported(budget.MaxTier))
        {
            return HardGate(
                "tier-unavailable:budget=" + budget.Quality + "/" + BackdropTextOf(source, sourceState));
        }

        // 硬门早退的统一形状（档位/链/来源一致，只有原因码不同）。
        SurfaceGlassTierOutcome HardGate(string reason)
        {
            var reach = ReachOf(composition, source, budget, declaredTier, admission, contentAbsent);
            return new SurfaceGlassTierOutcome(
                GlassTier.Unsupported,
                reason,
                reach,
                Resolve(declaredTier, reach, GlassTier.Unsupported),
                sourceState,
                source,
                declaredTier,
                true);
        }

        if (admission != SurfaceBackdropAdmission.Unknown && !admission.Admits())
        {
            var reach = ReachOf(composition, source, budget, declaredTier, admission, contentAbsent);
            return new SurfaceGlassTierOutcome(
                GlassTier.Unsupported,
                "carrier-unmet:backdrop",
                reach,
                Resolve(declaredTier, reach, GlassTier.Unsupported),
                sourceState,
                source,
                declaredTier,
                true);
        }

        // 逐效果独立求值：每项只读自己声明的轴，不再共享一个档序取 min。
        var effects = EvaluateEffects(table, composition, source, budget, declaredTier, admission);
        var tier = DeriveTier(effects, composition, budget, declaredTier, admission);
        var reachOk = ReachOf(composition, source, budget, declaredTier, admission, contentAbsent);
        if (!SurfaceTierCompat.IsSupported(tier) || !table.TryGet(tier, out _))
        {
            var declaredText = SurfaceTierCompat.IsSupported(tier) ? tier.ToString() : declaredTier.ToString();
            return new SurfaceGlassTierOutcome(
                SurfaceTierCompat.IsSupported(tier) ? tier : GlassTier.Unsupported,
                "glass-look-undeclared:" + declaredText,
                reachOk,
                Resolve(declaredTier, reachOk, tier),
                sourceState,
                source,
                declaredTier,
                true);
        }

        return new SurfaceGlassTierOutcome(
            tier,
            string.Empty,
            reachOk,
            Resolve(declaredTier, reachOk, tier),
            sourceState,
            source,
            declaredTier,
            false)
        {
            Effects = effects,
        };
    }

    /// <summary>背板状态的日志词：不可用取来源原因码，等待/可用取状态词（不把瞬态 token 冒充成失败原因）。</summary>
    private static string BackdropTextOf(SurfaceBackdropFrame source, SurfaceSourceState state)
        => state == SurfaceSourceState.Unavailable ? Value(source.Reason) : state.ToString();

    /// <summary>内容型降级的判定键（与其它扣减键同形：<c>&lt;域&gt;.&lt;事实&gt;</c>）。</summary>
    private const string ContentKey = "backdrop.content";

    /// <summary>内容型降级的原因码前缀（后缀 = <c>&lt;Key&gt;=&lt;Actual&gt;</c>，逐项同码）。</summary>
    private const string DegradeReason = "glass-optics-degraded:";

    /// <summary>
    /// 光学摘除账本（唯一来源 = 逐效果结论中被背板内容/来源/材质回退卡住的项）。
    /// <para>只记「能力本可兑现、但背板没有可用像素或材质自己不要背板」的项；能力轴达不到的项属于
    /// <see cref="FeatureGaps"/>，两类事实不合并。</para>
    /// </summary>
    private static IReadOnlyList<SurfaceGlassOpticsDegrade> DegradesOf(
        IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        var list = new List<SurfaceGlassOpticsDegrade>(3);
        foreach (var state in effects)
        {
            if (state.Active) continue;
            if (!state.Effect.DependsOnBackdrop()) continue;
            if (state.LimiterKey != ContentKey
                && state.LimiterKey != "backdrop.state"
                && state.LimiterKey != FallbackKey)
            {
                continue;
            }

            list.Add(new SurfaceGlassOpticsDegrade(
                state.Effect,
                state.LimiterKey,
                state.LimiterActual,
                state.LimiterKey == FallbackKey
                    ? FallbackReason + state.LimiterActual
                    : DegradeReason + state.LimiterKey + "=" + state.LimiterActual));
        }

        return list.Count == 0
            ? Array.Empty<SurfaceGlassOpticsDegrade>()
            : (IReadOnlyList<SurfaceGlassOpticsDegrade>)list;
    }

    /// <summary>逐效果取生效值（未登记/未生效 = 0）。</summary>
    private static float ValueOf(IReadOnlyList<SurfaceGlassEffectState> effects, SurfaceGlassFeature feature)
    {
        foreach (var state in effects)
        {
            if (state.Effect == feature) return state.Active ? state.Value : 0f;
        }

        return 0f;
    }

    /// <summary>是否至少有一项生效。</summary>
    private static bool AnyActive(IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        foreach (var state in effects)
        {
            if (state.Active) return true;
        }

        return false;
    }

    /// <summary>
    /// 规格档（兼容投影）：取「已生效的背板型效果」中的最高生效档；若一项都没有，则取能力包络档。
    /// <para>它只用于体外/日志/旧接口的包络表达，**不是**单项判定依据（单项一律走 <see cref="EffectActive"/>）。</para>
    /// </summary>
    private static GlassTier DeriveTier(
        IReadOnlyList<SurfaceGlassEffectState> effects,
        SurfaceCompositionCapability composition,
        SurfaceFrameBudget? budget,
        GlassTier declared,
        SurfaceBackdropAdmission admission)
    {
        var backdropTier = GlassTier.Unsupported;
        var any = false;
        foreach (var state in effects)
        {
            if (!state.Active || !state.Effect.DependsOnBackdrop()) continue;
            any = true;
            if (!SurfaceTierCompat.IsSupported(backdropTier) || (int)state.Tier > (int)backdropTier)
            {
                backdropTier = state.Tier;
            }
        }

        return any ? backdropTier : CapabilityTier(composition, budget, declared, admission);
    }

    /// <summary>能力包络档 = 声明 ∩ 合成 ∩ 预算 ∩ 准入（背景源不参与；它只约束依赖背板的项）。</summary>
    private static GlassTier CapabilityTier(
        SurfaceCompositionCapability composition,
        SurfaceFrameBudget? budget,
        GlassTier declared,
        SurfaceBackdropAdmission admission)
    {
        var tier = declared;
        if ((int)composition.MaxTier < (int)tier) tier = composition.MaxTier;
        if (budget is not null && (int)budget.MaxTier < (int)tier) tier = budget.MaxTier;
        if (admission != SurfaceBackdropAdmission.Unknown && !admission.Admits()) tier = GlassTier.Unsupported;
        return tier;
    }

    /// <summary>
    /// 逐效果独立求值（**单一判定实现**）：每项按自己的声明只读相关轴。
    /// <para>轴顺序与旧诊断链一致（合成 → 背板 → 预算 → 准入 → 声明），确保 <see cref="SurfaceGlassFeatureGap"/> 的
    /// <c>LimiterKey</c> 仍指向真正卡住的那一项。</para>
    /// </summary>
    private static IReadOnlyList<SurfaceGlassEffectState> EvaluateEffects(
        SurfaceGlassLookTable table,
        SurfaceCompositionCapability composition,
        SurfaceBackdropFrame source,
        SurfaceFrameBudget? budget,
        GlassTier declared,
        SurfaceBackdropAdmission admission)
    {
        var capabilityTier = CapabilityTier(composition, budget, declared, admission);
        var sourceState = source.State;
        var content = source.ContentState;
        var sourceUnavailable = sourceState == SurfaceSourceState.Unavailable;
        var waitable = sourceState.IsWaitable();
        var sourceCap = source.MaxTier;
        var states = new List<SurfaceGlassEffectState>(SurfaceGlassEffectRules.All.Count);

        foreach (var rule in SurfaceGlassEffectRules.All)
        {
            var tier = capabilityTier;
            var active = true;
            var limiterKey = string.Empty;
            var limiterActual = string.Empty;
            // 背板依赖只读登记表（唯一源）：规则表不再持有第二份布尔。
            var dependsOnBackdrop = SurfaceGlassParameterRegistry.DependsOnBackdrop(rule.Effect);

            if (!SurfaceTierCompat.IsSupported(capabilityTier))
            {
                active = false;
                limiterKey = "capability";
                limiterActual = "unsupported";
            }
            else if (budget is not null && !budget.Allows(rule.MinimumQuality))
            {
                active = false;
                limiterKey = "budget.quality";
                limiterActual = budget.Quality.ToString();
            }
            else if (table.FloorOf(rule.Effect) is not { } required)
            {
                // 该效果从未在声明表里出现过：不是「被卡住」，只是没有值。
                active = false;
                limiterKey = "declared.value";
                limiterActual = "none";
            }
            else if ((int)tier < (int)required)
            {
                active = false;
                var limiter = LimiterOf(rule.Effect, required, declared, composition, budget, source, admission, sourceState);
                limiterKey = limiter.Key;
                limiterActual = limiter.Actual;
            }
            else if (table.DeclaredValue(tier, rule.Effect) <= 0f)
            {
                active = false;
                limiterKey = "declared.value";
                limiterActual = tier.ToString();
            }
            else if (dependsOnBackdrop && sourceUnavailable)
            {
                active = false;
                limiterKey = "backdrop.state";
                limiterActual = sourceState.ToString();
            }
            else if (SurfaceGlassOpticsPolicy.Deactivates(content, rule.Effect))
            {
                // 内容态 → 摘哪几项只读策略表（它由两张登记表派生，不再与规则表并行判定）。
                active = false;
                limiterKey = ContentKey;
                limiterActual = content.ToString();
            }
            else if (dependsOnBackdrop && !waitable && sourceCap is { } cap)
            {
                // 只有「真实来源」才用种类上限收窄本项自己的档；等待态不扣（等得到再说）。
                if ((int)cap < (int)tier) tier = cap;
                if (!SurfaceTierCompat.IsSupported(tier))
                {
                    active = false;
                    limiterKey = "backdrop.kind";
                    limiterActual = source.Kind.ToString();
                }
                else if ((int)tier < (int)required)
                {
                    active = false;
                    var limiter = LimiterOf(rule.Effect, required, declared, composition, budget, source, admission, sourceState);
                    limiterKey = limiter.Key;
                    limiterActual = limiter.Actual;
                }
            }

            states.Add(new SurfaceGlassEffectState(
                rule.Effect,
                active,
                tier,
                active ? table.DeclaredValue(tier, rule.Effect) : 0f,
                limiterKey,
                limiterActual));
        }

        return states;
    }

    /// <summary>取第一个把该效果压到门槛以下的轴（轴序与旧诊断链一致）。</summary>
    private static (string Key, string Actual) LimiterOf(
        SurfaceGlassFeature feature,
        GlassTier required,
        GlassTier declared,
        SurfaceCompositionCapability composition,
        SurfaceFrameBudget? budget,
        SurfaceBackdropFrame source,
        SurfaceBackdropAdmission admission,
        SurfaceSourceState sourceState)
    {
        if ((int)composition.MaxTier < (int)required)
        {
            return ("composition.mode", composition.Mode.ToString());
        }

        if (SurfaceGlassParameterRegistry.DependsOnBackdrop(feature)
            && sourceState != SurfaceSourceState.Unavailable
            && source.MaxTier is { } cap
            && (int)cap < (int)required)
        {
            return ("backdrop.kind", source.Kind.ToString());
        }

        if (budget is not null && (int)budget.MaxTier < (int)required)
        {
            return ("budget.quality", budget.Quality.ToString());
        }

        if (admission != SurfaceBackdropAdmission.Unknown && !admission.Admits())
        {
            return ("carrier.backdrop", admission.ToString());
        }

        return (int)declared < (int)required
            ? ("declared.tier", declared.ToString())
            : ("declared.tier", required.ToString());
    }

    /// <summary>
    /// 从既有差距表与新逐效果结论重建差距：只保留「仍不可用且原因未变」的项。
    /// <para>门槛不在这里重算：能力轴的门槛来自声明，回退/交付都不改它。</para>
    /// </summary>
    private static IReadOnlyList<SurfaceGlassFeatureGap> RebuildGaps(
        IReadOnlyList<SurfaceGlassFeatureGap> gaps,
        IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        if (gaps.Count == 0) return gaps;

        var list = new List<SurfaceGlassFeatureGap>(gaps.Count);
        foreach (var gap in gaps)
        {
            foreach (var state in effects)
            {
                if (state.Effect != gap.Feature) continue;
                if (!state.Active
                    && state.LimiterKey == gap.LimiterKey
                    && state.LimiterActual == gap.LimiterActual)
                {
                    list.Add(gap);
                }

                break;
            }
        }

        return list.Count == 0
            ? Array.Empty<SurfaceGlassFeatureGap>()
            : (IReadOnlyList<SurfaceGlassFeatureGap>)list;
    }

    /// <summary>逐计算路径建兑现视图（未装配兑现表 ⇒ 空，旧行为零变化）。</summary>
    private static IReadOnlyList<SurfaceGlassDeliveryView> DeliveryViewsOf(
        SurfaceGlassLookTable table, GlassTier tier, IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        if (!table.Delivery.IsDeclared) return Array.Empty<SurfaceGlassDeliveryView>();

        var views = new List<SurfaceGlassDeliveryView>(SurfaceGlassDeliveryTable.Computes.Length);
        foreach (var compute in SurfaceGlassDeliveryTable.Computes)
        {
            views.Add(DeliveryViewOf(table, tier, compute, effects));
        }

        return views;
    }

    /// <summary>
    /// 单条计算路径的视图（**只看载体能力，不看本帧内容**）：已生效且兑现的档位项进 <c>Delivered</c>，
    /// 已生效但不兑现的进 <c>Missing</c>；叠加项（Fresnel）不兑现时只进 <c>Degraded</c>，不进集合。
    /// <para>能力轴达不到的项不进本视图（它们在 <see cref="FeatureGaps"/>）；内容型摘除也不进名字，
    /// 否则同一载体的名字会随帧内容抖动，无法对拍。</para>
    /// </summary>
    private static SurfaceGlassDeliveryView DeliveryViewOf(
        SurfaceGlassLookTable table,
        GlassTier tier,
        SurfaceGlassCompute compute,
        IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        var delivered = new List<SurfaceGlassFeature>(3);
        var missing = new List<SurfaceGlassFeature>(3);
        var degraded = new List<SurfaceGlassFeature>(4);
        foreach (var state in effects)
        {
            if (!state.Active) continue;

            // 档位项 = 依赖背板的三项；叠加项（Fresnel）只记账，不进集合（润边不随背板像素有无变化）。
            var tierItem = state.Effect.DependsOnBackdrop();
            if (table.Delivery.CellOf(compute, state.Effect).Delivers)
            {
                if (tierItem) delivered.Add(state.Effect);
                continue;
            }

            if (tierItem) missing.Add(state.Effect);
            degraded.Add(state.Effect);
        }

        return new SurfaceGlassDeliveryView(
            compute,
            SurfaceGlassDeliveryView.FormatName(
                tier, ComputeToken(compute), SurfaceGlassDeliveryView.OpticsTextOf(delivered)),
            delivered, missing, degraded);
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
            // 摘除不扣档：MaxTier 保持声明档（背板没有像素 ≠ 能力达不到）。
            steps.Add(new SurfaceGlassTierStep("degrade", ledger[0].Key, ledger[0].Actual, declared));
        }

        return new SurfaceGlassResolution(declared, reach.MaxReachable, effective, steps)
        {
            Degradations = ledger,
        };
    }

    /// <summary>
    /// 档位钳制链的唯一文本面：从判定记录投影（不另存第二份）——`reach` 步（<c>key=actual/maxTier</c>，判定序）
    /// 以 <c>+</c> 连接，末段 <c>-&gt;&lt;生效档&gt;</c> 为最终选中者。缺席的键 = 本次不构成判据（如未判定的 <c>carrier.backdrop</c>）。
    /// </summary>
    /// <param name="resolution">档位解析记录（唯一结构化事实）。</param>
    /// <param name="effective">最终生效档。</param>
    private static string ReachChainOf(SurfaceGlassResolution resolution, GlassTier effective)
    {
        var text = string.Empty;
        foreach (var step in resolution.Steps)
        {
            if (step.Stage != "reach") continue;
            if (text.Length > 0) text += "+";
            text += step.Key + "=" + step.Actual + "/" + step.MaxTier;
        }

        return text + "->" + effective;
    }

    /// <summary>σ 的日志词（不变文化；不打印无意义的尾零）。</summary>
    private static string SigmaText(float sigma)
        => sigma.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>逐键求可达上限（宿主键取最小；声明上限单列）。**唯一的 min 计算点**。</summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="source">背后内容源（不可用 ⇒ 视为背景源）。</param>
    /// <param name="budget">帧预算（null ⇒ 不参与）。</param>
    /// <param name="declared">声明档（仅用于把不构成扣减的键写成「上限 = 声明档」）。</param>
    /// <param name="admission">载体准入（Unknown ⇒ 不入链）。</param>
    /// <param name="contentAbsent">内容层是否为空/平坦（true ⇒ 背景源键退出可达链）。</param>
    public static SurfaceGlassReach ReachOf(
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
            if (source.State == SurfaceSourceState.Available)
            {
                limits.Add(new SurfaceGlassTierLimit(
                    "backdrop.kind", source.Kind.ToString(), source.MaxTier ?? declared));
            }
            else
            {
                // 不可用 / 等待都只摘「依赖背板像素」的项，不再把整块玻璃扣成未达层：
                // 可达链保留状态事实，但上限按声明档记；真正的逐效果摘除见 EvaluateEffects。
                limits.Add(new SurfaceGlassTierLimit(
                    "backdrop.state", source.State.ToString(), declared));
            }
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

    /// <summary>
    /// 能力轴造成的不可用清单（门槛取自声明表的最低非零档）。
    /// <para>背板内容/来源造成的摘除在 <see cref="SurfaceGlassOpticsDegrade"/>；算路兑现不了的项在
    /// <see cref="DeliveryViews"/>；三者各记各的，不合并成一张「不可用」清单。</para>
    /// </summary>
    private static IReadOnlyList<SurfaceGlassFeatureGap> GapsOf(
        SurfaceGlassLookTable table, IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        var gaps = new List<SurfaceGlassFeatureGap>(4);
        foreach (var state in effects)
        {
            if (state.Active) continue;
            if (table.FloorOf(state.Effect) is not { } required) continue;
            if (state.LimiterKey == ContentKey
                || state.LimiterKey == "backdrop.state"
                || state.LimiterKey == "carrier.compute"
                || state.LimiterKey == FallbackKey
                || state.LimiterKey == "declared.value"
                || state.LimiterKey == "capability")
            {
                continue;
            }

            gaps.Add(new SurfaceGlassFeatureGap(
                state.Effect, required, state.Tier, state.LimiterKey, state.LimiterActual));
        }

        return gaps.Count == 0 ? Array.Empty<SurfaceGlassFeatureGap>() : (IReadOnlyList<SurfaceGlassFeatureGap>)gaps;
    }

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
