#nullable enable

using System;
using Card.Contract.Plan;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Eval;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 四道闸模式翻译（**唯一实现**）：<see cref="UiRenderPlan"/> → <see cref="SurfacePipelineMode"/>。
/// <para>为什么需要：<c>SurfacePipelineMode.Volumetric</c> 此前作为字面量写在宿主装配里，
/// 于是「这个窗口是否合成」由宿主代码决定，而不是由声明 × 宿主事实裁决（14 号方案 D2）。
/// 本类只做翻译，不做裁决：裁决在 <see cref="UiRenderPlanFactory"/>。</para>
/// <para>约束：本类不写 <see cref="SurfaceCompositionRoot"/>；写入仍只经其 <c>Configure</c> 单点。</para>
/// </summary>
public static class UiPipelineModeFactory
{
    /// <summary>
    /// 按计划翻译四道闸模式（Legacy ⇒ 全关；Composed ⇒ 体积/旁带按声明、呈现开、求值档 Composite）。
    /// </summary>
    /// <param name="plan">唯一渲染计划。</param>
    public static SurfacePipelineMode ToSurfaceMode(UiRenderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var pipeline = plan.Pipeline;
        if (pipeline.PresentModel == UiPresentModel.Legacy)
        {
            return SurfacePipelineMode.Legacy;
        }

        return new SurfacePipelineMode
        {
            ProduceVolumes = pipeline.ProduceVolumes,
            WriteSideband = pipeline.WriteSideband,
            ComposedPresent = true,
            // 求值档只读计划（声明 × 宿主能力已在 Card 取小）：本类不再自判字面量。
            ScreenEvalTier = pipeline.EvalTier switch
            {
                UiEvalTier.Composite => SurfaceEvalDepthTier.Composite,
                UiEvalTier.BakedFaces => SurfaceEvalDepthTier.BakedFaces,
                _ => SurfaceEvalDepthTier.PageField,
            },
        };
    }
}
