#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 宿主事实里的三个档位键（声明 / 可达 / 预算）。
/// <para><b>唯一换算点</b>：材质解释器与逐面结论都只认这一份换算，禁各自再把 <see cref="GlassTier"/> 转一次 id。</para>
/// </summary>
/// <param name="Declared">声明档 id（null = 未声明 ⇒ 解释器标 <c>tier-undeclared</c>）。</param>
/// <param name="Reachable">可达档 id（null = 未判定）。</param>
/// <param name="Budget">预算档 id（null = 未声明）。</param>
public readonly record struct SurfaceTierIds(string? Declared, string? Reachable, string? Budget);

/// <summary>
/// 可达链投影（**唯一读取面**）：档位判定只由 <see cref="SurfaceGlassSpec.TierOf"/> 产出，本类型只做投影。
/// <para>消费方 = 窗口级选层（<c>SurfaceContractResolver</c>）与逐面结论构建（<c>SurfaceFaceResolutionTable</c>）；
/// 二者共用同一判定段 ⇒ 不存在「两套 tier 计算」。</para>
/// </summary>
/// <param name="Order">可达 order（&lt;0 = 未达层）。</param>
/// <param name="Reason">判定原因码（未降级 = 空串）。</param>
/// <param name="Limits">参与钳制的全部键（含声明上限）。</param>
/// <param name="Resolution">结构化档位链（无法判定时为 null）。</param>
public readonly record struct SurfaceTierReach(
    int Order,
    string Reason,
    IReadOnlyList<SurfaceGlassTierLimit> Limits,
    SurfaceGlassResolution? Resolution)
{
    /// <summary>无法判定（合成缺失 / 未声明档）：与「不可达」是两个事实。</summary>
    public static readonly SurfaceTierReach None =
        new(-1, string.Empty, Array.Empty<SurfaceGlassTierLimit>(), null);

    /// <summary>是否已达某个档（<c>Order &gt;= 0</c>）。</summary>
    public bool IsSupported => Order >= 0;

    /// <summary>投影一次档位判定（纯函数；不取光学参数）。</summary>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="declared">声明档（null = 未声明）。</param>
    /// <param name="budget">帧预算（null = 未声明）。</param>
    /// <param name="look">玻璃形态声明表（null ⇒ 空表）。</param>
    /// <param name="admission">载体准入。</param>
    public static SurfaceTierReach Of(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget,
        SurfaceGlassLookTable? look,
        SurfaceBackdropAdmission admission = SurfaceBackdropAdmission.Unknown)
    {
        var outcome = SurfaceGlassSpec.TierOf(composition, backdrop, declared, budget, look, admission);
        return new SurfaceTierReach(
            SurfaceTierCompat.OrderOf(outcome.Tier),
            outcome.Reason ?? string.Empty,
            outcome.Reach?.Limits ?? Array.Empty<SurfaceGlassTierLimit>(),
            outcome.Resolution);
    }

    /// <summary>宿主事实快照 → 解释器三键（**唯一换算**；未声明/未判定一律 null，禁把 Unsupported 当 t0）。</summary>
    /// <param name="facts">宿主事实快照（null ⇒ 三键全 null，解释器落 <c>tier-undeclared</c>）。</param>
    public static SurfaceTierIds IdsOf(SurfaceHostFactsSnapshot? facts)
    {
        if (facts is null) return new SurfaceTierIds(null, null, null);
        var declared = facts.Declared is { IsDeclared: true } d ? IdOf(d.Tier) : null;
        var reachable = facts.Composition is null ? null : IdOf(facts.Composition.MaxTier);
        var budget = facts.BudgetDeclared && facts.Budget is not null ? IdOf(facts.Budget.MaxTier) : null;
        return new SurfaceTierIds(declared, reachable, budget);

        static string? IdOf(GlassTier? tier)
            => tier is { } value && SurfaceTierCompat.OrderOf(value) >= 0
                ? "t" + SurfaceTierCompat.OrderOf(value).ToString(CultureInfo.InvariantCulture)
                : null;
    }
}
