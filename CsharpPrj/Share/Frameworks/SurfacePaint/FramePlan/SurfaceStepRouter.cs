#nullable enable

using System;
using Modules.Frameworks.SurfaceFrame;

namespace Share.SurfacePaint.FramePlan;

/// <summary>一个绘制 step 在载体中的唯一主投影归属。</summary>
public enum SurfaceStepRoute
{
    /// <summary>由通用背景/位图执行器绘制。</summary>
    ExecuteFrame = 0,

    /// <summary>由 BorderSpec 光学段执行；通用光栅器必须跳过。</summary>
    DelegateBorder = 1,

    /// <summary>由纹理/九宫格段执行；通用背景不得重复铺图。</summary>
    DelegateTexture = 2,

    /// <summary>没有合法投影 owner，必须产生 issue。</summary>
    Unsupported = 3,
}

/// <summary>
/// GDI/CSS 共用的 step 路由与问题词。
/// <para>路由只看计划已经裁定的 <see cref="SurfaceProjectionOwner"/>，不再根据 Op 或材质类型猜语义；
/// 因此合法的 Backdrop→Tint（Owner=Frame）与 Specular→Tint（Owner=BorderModel）不会被一并删除。</para>
/// </summary>
public static class SurfaceStepRouter
{
    /// <summary>取唯一执行路由。</summary>
    public static SurfaceStepRoute Route(SurfaceDrawStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.ProjectionOwner switch
        {
            SurfaceProjectionOwner.Frame => SurfaceStepRoute.ExecuteFrame,
            SurfaceProjectionOwner.BorderModel => SurfaceStepRoute.DelegateBorder,
            SurfaceProjectionOwner.Texture => SurfaceStepRoute.DelegateTexture,
            _ => SurfaceStepRoute.Unsupported,
        };
    }

    /// <summary>委派步骤的稳定问题码；它不是绘制失败，而是防止第二次主绘制的审计事实。</summary>
    public static string DelegationIssue(SurfaceDrawStep step)
        => Route(step) switch
        {
            SurfaceStepRoute.DelegateBorder => "op-delegated-border",
            SurfaceStepRoute.DelegateTexture => "op-delegated-texture",
            SurfaceStepRoute.Unsupported => "layer-projected-twice",
            _ => throw new ArgumentException("Frame step 不属于委派出口。", nameof(step)),
        };

    /// <summary>未映射算子的统一问题码；载体细节仍可追加 <c>:Op:reason</c>。</summary>
    public static string UnmappedIssue(SurfaceDrawOp op, string? reason = null)
    {
        var code = "op-unmapped:" + SurfaceDrawOpVocabulary.CanonicalName(op);
        return string.IsNullOrWhiteSpace(reason) ? code : code + ":" + reason;
    }
}
