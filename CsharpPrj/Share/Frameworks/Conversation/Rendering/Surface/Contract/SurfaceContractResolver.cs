#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 契约裁决（**唯一选层入口**）：全部载体只经此调用 <see cref="SurfaceGlassSpec.Clamp"/>。
/// <para>存在意义：此前 <c>SurfaceHostFacts.Glass</c> 与 <c>SurfaceGlassPlan.Negotiate</c> 各调一次 <c>Clamp</c>，
/// 同一事实两个调用点 ⇒ 参数漂移无人发现。收敛后 <c>Clamp</c> 调用点 = 1。</para>
/// </summary>
public static class SurfaceContractResolver
{
    /// <summary>唯一选层调用（纯函数；同输入必得同输出）。</summary>
    /// <param name="composition">合成能力。</param>
    /// <param name="backdrop">背板帧。</param>
    /// <param name="declared">声明上限（null = 未声明）。</param>
    /// <param name="budget">帧预算（null = 未声明）。</param>
    /// <param name="look">形态声明表（null = 未装配 ⇒ 显式降级）。</param>
    /// <param name="admission">载体准入。</param>
    public static SurfaceGlassSpec ResolveSpec(
        SurfaceCompositionCapability? composition,
        SurfaceBackdropFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget,
        SurfaceGlassLookTable? look,
        SurfaceBackdropAdmission admission = SurfaceBackdropAdmission.Unknown)
        => SurfaceGlassSpec.Clamp(composition, backdrop, declared, budget, look, admission);

    /// <summary>宿主事实快照 → 裁决产物（唯一映射）。</summary>
    /// <param name="facts">宿主事实快照。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id。</param>
    /// <param name="faceKey">面键（槽）。</param>
    /// <param name="precompositeOpaque">该通道是否强制预合成不透明（属性通道 = true）。</param>
    public static SurfaceRenderContract Resolve(
        in SurfaceHostFactsSnapshot facts,
        string carrier,
        string channel,
        string faceKey,
        bool precompositeOpaque = false)
    {
        var spec = ResolveSpec(
            facts.Composition,
            facts.Backdrop.FromTextureFrame(),
            facts.Declared is { IsDeclared: true } declared ? declared.Tier : null,
            facts.BudgetDeclared ? facts.Budget : null,
            facts.Look,
            facts.Admission);

        return Describe(spec, carrier, channel, faceKey, precompositeOpaque);
    }

    /// <summary>选层结论 → 裁决产物。</summary>
    /// <param name="spec">选层结论。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id。</param>
    /// <param name="faceKey">面键（槽）。</param>
    /// <param name="precompositeOpaque">是否强制预合成不透明。</param>
    public static SurfaceRenderContract Describe(
        SurfaceGlassSpec spec,
        string carrier,
        string channel,
        string faceKey,
        bool precompositeOpaque = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var glass = SurfaceTierCompat.IsSupported(spec.Tier);
        var backdrop = !glass
            ? SurfaceBackdropPresentation.None
            : spec.SupportsBlur ? SurfaceBackdropPresentation.Blurred : SurfaceBackdropPresentation.Emulated;
        var alpha = precompositeOpaque
            ? SurfaceAlphaComposition.PrecompositeOpaque
            : SurfaceAlphaComposition.Preserve;
        var pixel = !glass
            ? spec.Tier == GlassTier.Unsupported ? SurfaceFacePixel.Unsupported : SurfaceFacePixel.Solid
            : spec.SupportsBlur && backdrop == SurfaceBackdropPresentation.Blurred
                ? SurfaceFacePixel.Glass
                : SurfaceFacePixel.EmulatedGlass;

        var steps = string.IsNullOrEmpty(spec.Reason)
            ? Array.Empty<SurfaceClampStepView>()
            : new[] { new SurfaceClampStepView("tier", spec.Tier.ToString(), spec.Tier.ToString()) };
        var trace = new SurfaceContractTrace(carrier ?? string.Empty, channel ?? string.Empty, faceKey ?? string.Empty, "-", steps);

        return new SurfaceRenderContract(
            carrier ?? string.Empty,
            channel ?? string.Empty,
            faceKey ?? string.Empty,
            spec.Tier,
            spec.Tier,
            spec.Reason ?? string.Empty,
            steps,
            spec.SupportsBlur,
            spec.Dispersion,
            spec.Fallback.ToString(),
            backdrop,
            alpha,
            pixel,
            trace);
    }

    /// <summary>
    /// 宿主事实 → 材质计划（**唯一换算入口**：声明表 + 面 + 载体 + 预算）。
    /// <para>档位结论由解释器单点给出（<see cref="SurfaceTierState"/> 三态可区分），载体只读计划，
    /// 不再各自算一遍档位/算子。</para>
    /// </summary>
    /// <param name="table">材质表（声明派生）。</param>
    /// <param name="facts">宿主事实快照。</param>
    /// <param name="materialId">材质 id（查表键，不参与判定）。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id（draw / property / css）。</param>
    /// <param name="faceKey">面键（槽）。</param>
    public static SurfaceMaterialPlan ResolveMaterial(
        SurfaceMaterialTable table,
        in SurfaceHostFactsSnapshot facts,
        string materialId,
        string carrier,
        string channel,
        string faceKey)
    {
        ArgumentNullException.ThrowIfNull(table);
        var declared = facts.Declared is { IsDeclared: true } tier ? TierIdOf(tier.Tier) : null;
        var reachable = facts.Composition is null ? null : TierIdOf(facts.Composition.MaxTier);
        var budgetTier = facts.BudgetDeclared && facts.Budget is not null ? TierIdOf(facts.Budget.MaxTier) : null;

        var face = new SurfaceFaceFacts(faceKey ?? string.Empty, materialId ?? string.Empty, declared, reachable, budgetTier);
        var budget = budgetTier is null ? (SurfaceMaterialBudget?)null : new SurfaceMaterialBudget(budgetTier);
        return SurfaceMaterialInterpreter.Resolve(
            table, face, new SurfaceCarrierFacts(carrier ?? string.Empty, channel ?? "draw"), budget);
    }

    /// <summary>
    /// 计划包 → 某槽的材质计划（**绑定面已闭合**：槽 → 材质 id 由计划包解析给出）。
    /// <para>计划包未覆盖该槽（未装配/未解析）⇒ 显式 null；**不伪造** <c>material-unknown</c> 计划。</para>
    /// </summary>
    /// <param name="bundle">表面计划包（含 `MaterialPlans` 与槽→材质 id 绑定）。</param>
    /// <param name="slot">材质槽。</param>
    public static SurfaceMaterialPlan? ResolveMaterial(SurfacePlanBundle bundle, string slot)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return bundle.MaterialPlans.TryGetValue(slot ?? string.Empty, out var planned) ? planned : null;
    }

    /// <summary>枚举档 → 档 id（未达层 ⇒ null，禁把 Unsupported 当 t0）。</summary>
    private static string? TierIdOf(GlassTier? tier)
        => tier is { } value && SurfaceTierCompat.OrderOf(value) >= 0
            ? "t" + SurfaceTierCompat.OrderOf(value).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;

    /// <summary>裁决产物 → 面计划（唯一投影；互斥组合由 <see cref="SurfaceFacePlan.Create"/> 拒绝）。</summary>
    /// <param name="slot">槽名。</param>
    /// <param name="contract">裁决产物。</param>
    /// <param name="pixelDecidable">该通道是否允许像素裁决。</param>
    public static SurfaceFacePlan Plan(string slot, SurfaceRenderContract contract, bool pixelDecidable = true)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return SurfaceFacePlan.Create(
            slot,
            contract,
            contract.Backdrop,
            contract.Alpha,
            contract.Pixel,
            pixelDecidable,
            contract.TierReason);
    }
}
