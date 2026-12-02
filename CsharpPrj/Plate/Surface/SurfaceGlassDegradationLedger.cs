#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// 玻璃降级账本（**四本账的唯一容器**）：逐效果结论 / 能力差距 / 内容型摘除 / 载体兑现视图。
/// <para>为什么必须收进一个类型：四本账曾并列在 <see cref="SurfaceGlassSpec"/> 上且各自可写，
/// 交付变换只改其中几本（<c>ForDelivery</c> 只改 <c>Effects</c>，<c>WithoutBackdrop</c> 改四本），
/// 新增变换时必须人工记住「四本都要同步」。收口后调用方只能经本类型返回新账本，
/// 结构上不存在「只更新其中一本」的路径。</para>
/// <para>本类型不可变：所有变换返回新实例；<see cref="SourceEffects"/> 是交付变换前的 canonical 源，
/// 保证连续变换不会把上一算路的否定固化。</para>
/// </summary>
public sealed class SurfaceGlassDegradationLedger
{
    /// <summary>材质回退的判定键（与其它扣减键同形）。</summary>
    public const string FallbackKey = "material.fallback";

    /// <summary>材质回退原因码前缀。</summary>
    public const string FallbackReason = "material-fallback:";

    /// <summary>内容型降级的判定键（与其它扣减键同形：<c>&lt;域&gt;.&lt;事实&gt;</c>）。</summary>
    internal const string ContentKey = "backdrop.content";

    /// <summary>内容型降级的原因码前缀（后缀 = <c>&lt;Key&gt;=&lt;Actual&gt;</c>，逐项同码）。</summary>
    internal const string DegradeReason = "glass-optics-degraded:";

    /// <summary>空账本（未装配 / 不透明规格 / 无逐效果结论）。</summary>
    public static readonly SurfaceGlassDegradationLedger Empty = new(
        Array.Empty<SurfaceGlassEffectState>(),
        Array.Empty<SurfaceGlassFeatureGap>(),
        Array.Empty<SurfaceGlassOpticsDegrade>(),
        Array.Empty<SurfaceGlassDeliveryView>(),
        Array.Empty<SurfaceGlassEffectState>());

    private SurfaceGlassDegradationLedger(
        IReadOnlyList<SurfaceGlassEffectState> effects,
        IReadOnlyList<SurfaceGlassFeatureGap> featureGaps,
        IReadOnlyList<SurfaceGlassOpticsDegrade> opticsDegrades,
        IReadOnlyList<SurfaceGlassDeliveryView> deliveryViews,
        IReadOnlyList<SurfaceGlassEffectState> sourceEffects)
    {
        Effects = effects;
        FeatureGaps = featureGaps;
        OpticsDegrades = opticsDegrades;
        DeliveryViews = deliveryViews;
        SourceEffects = sourceEffects;
    }

    /// <summary>逐效果独立结论（单项门控的唯一数据来源）。</summary>
    public IReadOnlyList<SurfaceGlassEffectState> Effects { get; }

    /// <summary>能力轴达不到的逐项清单（档位型）。</summary>
    public IReadOnlyList<SurfaceGlassFeatureGap> FeatureGaps { get; }

    /// <summary>内容/来源/回退造成的逐项摘除（内容型）。</summary>
    public IReadOnlyList<SurfaceGlassOpticsDegrade> OpticsDegrades { get; }

    /// <summary>逐计算路径的兑现视图（载体型）。</summary>
    public IReadOnlyList<SurfaceGlassDeliveryView> DeliveryViews { get; }

    /// <summary>交付变换前的逐效果结论（canonical 源；空 ⇒ 与 <see cref="Effects"/> 同源）。</summary>
    internal IReadOnlyList<SurfaceGlassEffectState> SourceEffects { get; }

    /// <summary>本次是否有光学项被摘除（内容型/回退型）。</summary>
    public bool OpticsDegraded => OpticsDegrades.Count > 0;

    /// <summary>一次选层的四本账唯一构造入口（摘除账本由逐效果结论派生）。</summary>
    /// <param name="effects">逐效果结论。</param>
    /// <param name="featureGaps">能力型差距。</param>
    /// <param name="deliveryViews">逐算路兑现视图。</param>
    public static SurfaceGlassDegradationLedger Create(
        IReadOnlyList<SurfaceGlassEffectState> effects,
        IReadOnlyList<SurfaceGlassFeatureGap> featureGaps,
        IReadOnlyList<SurfaceGlassDeliveryView> deliveryViews)
        => new(effects, featureGaps, DegradesOf(effects), deliveryViews, effects);

    /// <summary>取某项的独立结论（未登记 ⇒ null）。</summary>
    /// <param name="feature">光学项。</param>
    public SurfaceGlassEffectState? EffectOf(SurfaceGlassFeature feature)
    {
        foreach (var state in Effects)
        {
            if (state.Effect == feature) return state;
        }

        return null;
    }

    /// <summary>取某计算路径的兑现视图（未装配 ⇒ null，调用方必须按「未判定」处理）。</summary>
    /// <param name="compute">计算路径。</param>
    public SurfaceGlassDeliveryView? DeliveryOf(SurfaceGlassCompute compute)
    {
        foreach (var view in DeliveryViews)
        {
            if (view.Compute == compute) return view;
        }

        return null;
    }

    /// <summary>是否存在任何**依赖背板像素**且已生效的项（模糊 / 折射 / 色散）。</summary>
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
    /// 交付变换（**四本一次更新**）：只把该算路兑现不了的项标成不生效；
    /// 差距/摘除/兑现视图的原语义不变（兑现视图描述「原声明在算路上兑不兑现」）。
    /// </summary>
    /// <param name="compute">计算路径。</param>
    public SurfaceGlassDegradationLedger ForDelivery(SurfaceGlassCompute compute)
    {
        var view = DeliveryOf(compute);
        if (view is null || view.Degraded.Count == 0) return this;

        // 始终从 canonical 表重建：Effects 可能已带上一算路的 carrier.compute 否定，
        // 在它之上再摘会让「本算路能兑现」的项永久失效。
        var source = SourceEffects.Count > 0 ? SourceEffects : Effects;
        var computeToken = ComputeToken(compute);
        var effects = MapEffects(source, state => Drops(view.Degraded, state.Effect)
            ? state with
            {
                Active = false,
                Value = 0f,
                LimiterKey = "carrier.compute",
                LimiterActual = computeToken,
            }
            : state);
        return new SurfaceGlassDegradationLedger(effects, FeatureGaps, OpticsDegrades, DeliveryViews, source);
    }

    /// <summary>
    /// 材质回退变换（**四本一次更新**）：只摘「当前生效且依赖背板像素」的项，并同步重建
    /// 摘除账本与差距表；兑现视图清空（本规格已不采背板，保留会让读者读到相反结论）。
    /// </summary>
    /// <param name="fallbackKey">材质声明的回退形态键（空 ⇒ <c>flat</c>）。</param>
    /// <param name="blurSigma">当前模糊 σ（旧规格无逐效果表时用于补账）。</param>
    /// <param name="refractStrength">当前折射强度（同上）。</param>
    /// <param name="dispersion">当前色散（同上）。</param>
    public SurfaceGlassDegradationLedger WithoutBackdrop(
        string fallbackKey, float blurSigma, float refractStrength, float dispersion)
    {
        var key = string.IsNullOrWhiteSpace(fallbackKey) ? "flat" : fallbackKey.Trim();
        var source = SourceEffects.Count > 0 ? SourceEffects : Effects;
        // 只摘「当前生效且依赖背板像素」的项：inactive 项已被别的轴卡住（backdrop.kind / budget.quality …），
        // 它的 limiter 是真相，不能被回退原因覆盖。
        var effects = MapEffects(source, state =>
            state.Active && state.Effect.DependsOnBackdrop()
                ? state with
                {
                    Active = false,
                    Value = 0f,
                    LimiterKey = FallbackKey,
                    LimiterActual = key,
                }
                : state);

        IReadOnlyList<SurfaceGlassOpticsDegrade> degradations;
        if (effects.Count > 0)
        {
            // 账本从新结论统一重建（内容/来源型 + 本次回退型）：不再在旧账本上「有则跳过、无则追加」，
            // 否则同一项会在 Effects 与 OpticsDegrades 里各留一个不同原因。
            degradations = DegradesOf(effects);
        }
        else
        {
            // 旧规格（无逐效果表）：按生效值补账，行为与旧实现一致。
            var legacy = new List<SurfaceGlassOpticsDegrade>(3);
            if (blurSigma > 0f)
            {
                legacy.Add(new SurfaceGlassOpticsDegrade(
                    SurfaceGlassFeature.Blur, FallbackKey, key, FallbackReason + key));
            }

            if (refractStrength > 0f)
            {
                legacy.Add(new SurfaceGlassOpticsDegrade(
                    SurfaceGlassFeature.Refract, FallbackKey, key, FallbackReason + key));
            }

            if (dispersion > 0f)
            {
                legacy.Add(new SurfaceGlassOpticsDegrade(
                    SurfaceGlassFeature.Dispersion, FallbackKey, key, FallbackReason + key));
            }

            degradations = legacy.Count == 0
                ? Array.Empty<SurfaceGlassOpticsDegrade>()
                : (IReadOnlyList<SurfaceGlassOpticsDegrade>)legacy;
        }

        // 差距表从新结论重建：inactive 项的原原因未变 ⇒ 保留；被回退接管的项不进差距。
        var gaps = effects.Count > 0 ? RebuildGaps(FeatureGaps, effects) : FeatureGaps;
        return new SurfaceGlassDegradationLedger(
            effects, gaps, degradations, Array.Empty<SurfaceGlassDeliveryView>(), effects);
    }

    /// <summary>
    /// 光学摘除账本（唯一来源 = 逐效果结论中被背板内容/来源/材质回退卡住的项）。
    /// <para>只记「能力本可兑现、但背板没有可用像素或材质自己不要背板」的项；能力轴达不到的项属于
    /// <see cref="FeatureGaps"/>，两类事实不合并。</para>
    /// </summary>
    private static IReadOnlyList<SurfaceGlassOpticsDegrade> DegradesOf(
        IReadOnlyList<SurfaceGlassEffectState> effects)
    {
        var list = new List<SurfaceGlassOpticsDegrade>(3);
        // 账本按**轴**唯一：同一 (Key, Actual) 只保留首条（逐效果事实仍在 Effects 表里，逐项可读）。
        var axes = new HashSet<string>(StringComparer.Ordinal);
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

            var axis = state.LimiterKey + "=" + state.LimiterActual;
            if (!axes.Add(axis)) continue;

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
    private static bool Drops(IReadOnlyList<SurfaceGlassFeature> features, SurfaceGlassFeature feature)
    {
        foreach (var item in features)
        {
            if (item == feature) return true;
        }

        return false;
    }

    /// <summary>算路段的机器词（与 <c>carrier.compute</c> 的受控值同词：cpu / engine / css）。</summary>
    private static string ComputeToken(SurfaceGlassCompute compute) => compute switch
    {
        SurfaceGlassCompute.Cpu => "cpu",
        SurfaceGlassCompute.Engine => "engine",
        SurfaceGlassCompute.Css => "css",
        _ => throw new ArgumentOutOfRangeException(nameof(compute), compute, null),
    };
}
