#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface.Contract;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 玻璃计划（**装配与降级账本**）：选层结论 + 阶段所有权 + 降级原因。
/// <para>选层仍由 <see cref="SurfaceGlassSpec.Describe"/> 单一裁决；本类不复制选层算法。</para>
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

}

