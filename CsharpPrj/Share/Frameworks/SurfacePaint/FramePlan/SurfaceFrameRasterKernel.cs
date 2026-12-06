#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.SurfaceFrame;

namespace Share.SurfacePaint.FramePlan;

/// <summary>
/// GDI/CSS 共用的帧 step 执行内核：只负责顺序、唯一 owner 路由、委派/丢弃统计和问题码。
/// <para>它不引用 Graphics、浏览器或材质类型；具体颜色、几何、模糊与 CSS 语法由载体 execute 委托实现。</para>
/// </summary>
public static class SurfaceFrameRasterKernel
{
    /// <summary>逐 step 执行同一面计划。</summary>
    /// <param name="face">统一面计划。</param>
    /// <param name="reportIssue">记录稳定问题码（step + code）。</param>
    /// <param name="execute">Frame owner 的具体算子实现；true=已落笔/已生成声明，false=未完成。</param>
    public static SurfaceFrameRasterResult Run(
        SurfaceFaceDrawPlan face,
        Action<SurfaceDrawStep, string> reportIssue,
        Func<SurfaceDrawStep, bool> execute,
        Action<SurfaceDrawStep, string>? reportDelegation = null)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentNullException.ThrowIfNull(reportIssue);
        ArgumentNullException.ThrowIfNull(execute);

        var issues = new List<string>();
        var painted = 0;
        var dropped = 0;
        var delegated = 0;
        foreach (var step in face.Steps)
        {
            var route = SurfaceStepRouter.Route(step);
            if (route is SurfaceStepRoute.DelegateBorder or SurfaceStepRoute.DelegateTexture)
            {
                delegated++;
                var code = SurfaceStepRouter.DelegationIssue(step);
                issues.Add(code);
                if (reportDelegation is null) reportIssue(step, code);
                else reportDelegation(step, code);
                continue;
            }

            if (route == SurfaceStepRoute.Unsupported)
            {
                dropped++;
                var code = SurfaceStepRouter.DelegationIssue(step);
                issues.Add(code);
                reportIssue(step, code);
                continue;
            }

            if (execute(step)) painted++;
            else dropped++;
        }

        return SurfaceFrameRasterResult.Of(painted, dropped, issues, delegated);
    }
}
