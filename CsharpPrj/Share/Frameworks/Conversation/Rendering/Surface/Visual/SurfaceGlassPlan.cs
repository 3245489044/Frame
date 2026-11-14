#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 玻璃计划（**装配与降级账本**）：选层结论 + 阶段所有权 + 降级原因。
/// <para>选层仍由 <see cref="SurfaceGlassSpec.Clamp"/> 单一裁决；本类不复制选层算法。</para>
/// </summary>
/// <param name="Spec">选层结论（tier/参数/fallback/reason）。</param>
/// <param name="Ownership">阶段所有权（Engine 只接管它拥有的阶段）。</param>
/// <param name="Degradations">降级原因码（稳定去重）。</param>
/// <param name="Reason">计划级原因（可用时为空）。</param>
public sealed record SurfaceGlassPlan(
    SurfaceGlassSpec Spec,
    SurfaceStageOwnership Ownership,
    IReadOnlyList<string> Degradations,
    string Reason)
{
    /// <summary>
    /// 生效层级（**包络**：声明 ∩ 可达 ∩ 准入）。不代表各项光学都开着 ——
    /// 内容型降级下它仍是 T0..T4，而 Blur/Refract/Dispersion 已为 0。
    /// 单项光学请读 <see cref="SurfaceGlassSpec.FeatureActive"/> 或 <see cref="SurfaceGlassSpec.OpticsDegrades"/>。
    /// <para>**窗口级**事实：逐卡按槽契约的覆写发生在合成侧，不回写本记录（合成侧要么另设逐卡出口，要么按聚合规则取最严，
    /// 不得把本值当作逐卡结论）。</para>
    /// </summary>
    public GlassTier Tier => Spec.Tier;

    /// <summary>未达层时的降级形态。</summary>
    public SurfaceGlassFallback Fallback => Spec.Fallback;

    /// <summary>该阶段是否由引擎帧执行。</summary>
    public bool EngineOwns(SurfacePaintStage stage)
        => Ownership.OwnedBy(stage, SurfaceStageOwner.EngineFrame);

    /// <summary>
    /// 装配计划（声明值版）：玻璃形态从 <paramref name="look"/> 读取；未登记 ⇒ 空表 ⇒ 显式降级。
    /// <para>**背板降级码的唯一所有者**：本方法把状态折成码并写进 <see cref="Degradations"/>；
    /// 调用方只搬运该清单，禁按同一状态再补一次码（否则同一状态会有两个结论）。</para>
    /// </summary>
    /// <param name="composition">合成能力。</param>
    /// <param name="backdrop">背后内容源。</param>
    /// <param name="budget">帧预算。</param>
    /// <param name="declared">声明层级上限。</param>
    /// <param name="look">玻璃形态声明表。</param>
    /// <param name="admission">载体对 backdrop 的兑现等级（缺省 <see cref="SurfaceBackdropAdmission.Unknown"/> = 未判定）。</param>
    public static SurfaceGlassPlan Negotiate(
        SurfaceCompositionCapability? composition,
        SurfaceTextureFrame? backdrop,
        SurfaceFrameBudget? budget,
        GlassTier? declared,
        SurfaceGlassLookTable? look,
        SurfaceBackdropAdmission admission = SurfaceBackdropAdmission.Unknown)
    {
        var spec = SurfaceGlassSpec.Clamp(composition, backdrop.FromTextureFrame(), declared, budget, look, admission);
        var ownership = SurfaceStageOwnership.Resolve(spec.Tier, composition?.Mode ?? SurfaceCompositionMode.None);
        var degradations = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.Reason)) degradations.Add(spec.Reason!);
        // 内容为空/平坦：玻璃仍在，只是摘了依赖背板的光学项。原因码已由 spec.Reason 给出（逐项事实在
        // Spec.OpticsDegrades），此处**不再**记成「背板不可用」——那会与「玻璃消失」混淆。
        // 来源可按状态映射（**唯一映射** = 声明层 SurfaceSourceStateRules.DegradeCodeOf）：
        // 只有 Unavailable 记已登记码；InProgress / NotRequested 不是降级（旧实现按「有没有源」判，
        // 把「进行中」误读成「不可用」）。
        if (spec.OpticsDegrades.Count == 0)
        {
            var code = backdrop is null
                ? SurfaceSourceStateRules.TokenUnavailable          // null 不等于某个状态，仍记不可用
                : SurfaceSourceStateRules.DegradeCodeOf(backdrop.State);
            if (code.Length > 0) degradations.Add(code);
        }

        foreach (var stage in Enum.GetValues<SurfacePaintStage>())
        {
            if (ownership.Of(stage) == SurfaceStageOwner.None) degradations.Add("stage-orphan:" + stage);
        }

        return new SurfaceGlassPlan(
            spec,
            ownership,
            SurfaceRenderFacts.Distinct(degradations),
            spec.Reason ?? string.Empty);
    }
}
