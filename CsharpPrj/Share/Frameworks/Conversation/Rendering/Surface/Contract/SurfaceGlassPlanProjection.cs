#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 选层结论 → 装配与降级账本（**唯一投影**）。
/// <para>此前该逻辑寄居在 <c>SurfaceGlassPlan.Negotiate</c> 上，与选层同处一个方法；现拆成「选择（Resolver）+ 投影（本类）」，
/// 调用方不再需要一份自己的参数表，避免同一事实两个入口。</para>
/// <para><b>背板降级码唯一所有者</b>：本类把状态折成码并写进清单；调用方只搬运，禁按同一状态再补一次。</para>
/// </summary>
public static class SurfaceGlassPlanProjection
{
    /// <summary>装配计划（声明值版）。</summary>
    /// <param name="spec">选层结论。</param>
    /// <param name="composition">合成能力（缺 ⇒ 阶段所有权按 None 计）。</param>
    /// <param name="backdrop">背后内容源（null ⇒ 记不可用）。</param>
    public static SurfaceGlassPlan Build(
        SurfaceGlassSpec spec,
        SurfaceCompositionCapability? composition,
        SurfaceTextureFrame? backdrop)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var ownership = SurfaceStageOwnership.Resolve(spec.Tier, composition?.Mode ?? SurfaceCompositionMode.None);
        var degradations = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.Reason)) degradations.Add(spec.Reason!);

        // 内容为空/平坦：玻璃仍在，只摘依赖背板的光学项；原因码已由 spec.Reason 给出，此处不再记成「背板不可用」。
        // 来源状态按状态映射（唯一映射 = SurfaceSourceStateRules.DegradeCodeOf）：只有 Unavailable 记已登记码。
        if (spec.OpticsDegrades.Count == 0)
        {
            var code = backdrop is null
                ? SurfaceSourceStateRules.TokenUnavailable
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
