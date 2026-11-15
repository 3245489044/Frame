#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 帧计划器（**唯一 Build**）：把已解析的载体事实编译成 <see cref="SurfaceFramePlan"/>。
/// <para>职责只有三件：① 定序（<c>(Depth, 声明序)</c>）② 能力降级（查能力表并记原因）③ 装配（INV-1 由 Create 兜底）。</para>
/// <para>本类不读材质名/档位/载体 API：材质 → 层输入由载体侧工厂完成（唯一转换点）。</para>
/// </summary>
public static class SurfaceFramePlanner
{
    /// <summary>编译一帧计划（同一输入两次调用逐字段相等）。</summary>
    /// <param name="request">计划输入（不得含载体类型）。</param>
    public static SurfaceFramePlan Build(SurfaceFramePlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validated();

        var issues = new List<SurfaceFrameIssue>();

        var pageSteps = BuildSteps(
            request.PageField.Layers, request.Capability, request.PageField.BackdropAvailable,
            subject: null, surfaceKey: "page-field", issues, out var pageDrop);
        var pageReason = request.PageField.UnavailableReason is { Length: > 0 } unavailablePage
            ? unavailablePage
            : pageSteps.Count > 0
                ? string.Empty
                : pageDrop ?? "page-field-no-visible-op";
        var pageField = SurfacePageFieldPlan.Create(request.PageField.ClearArgb, pageSteps, pageReason);

        var orderedFaces = OrderFaces(request.Faces);
        var faces = new List<SurfaceFaceDrawPlan>(orderedFaces.Count);
        for (var i = 0; i < orderedFaces.Count; i++)
        {
            var face = orderedFaces[i];
            if (face.LayerIssues is { Count: > 0 } layerIssues)
            {
                for (var j = 0; j < layerIssues.Count; j++)
                {
                    issues.Add(new SurfaceFrameIssue("layer-unsupported", layerIssues[j], face.CardKey));
                }
            }

            IReadOnlyList<SurfaceDrawStep> steps;
            string? drop = null;
            if (face.UnavailableReason is { Length: > 0 })
            {
                steps = Array.Empty<SurfaceDrawStep>();
            }
            else
            {
                steps = BuildSteps(
                    face.Layers, request.Capability, face.Glass.BackdropAvailable,
                    subject: face.CardKey, surfaceKey: face.Slot, issues, out drop);
            }

            var reason = face.UnavailableReason is { Length: > 0 } unavailableFace
                ? unavailableFace
                : steps.Count > 0
                    ? string.Empty
                    : drop ?? "face-no-visible-op";

            faces.Add(SurfaceFaceDrawPlan.Create(
                face.Slot, face.CardKey, face.BoundsDip, face.ClipDip,
                face.RadiusDip, face.Depth, face.IsGlass, face.BackdropKey, steps, reason));
        }

        return SurfaceFramePlan.Create(
            request.Carrier, request.View, request.ViewportDip, pageField, faces, issues);
    }

    /// <summary>
    /// 单层集合 → 步骤：定序 → 能力协商（降级/丢弃均记账）→ 装配。
    /// </summary>
    /// <param name="layers">层事实（可空/空 ⇒ 无步骤）。</param>
    /// <param name="capability">载体能力集。</param>
    /// <param name="backdropAvailable">本面背板是否可采样（关 ⇒ 模糊先降级）。</param>
    /// <param name="subject">问题主体（卡键；页场 ⇒ null）。</param>
    /// <param name="surfaceKey">诊断定位（槽/页场键）。</param>
    /// <param name="issues">帧级问题收集器。</param>
    /// <param name="firstDrop">首个丢弃原因（无步骤时作为 INV-1 原因）。</param>
    private static IReadOnlyList<SurfaceDrawStep> BuildSteps(
        IReadOnlyList<SurfaceLayerPlanInput>? layers,
        SurfaceOpCapability capability,
        bool backdropAvailable,
        string? subject,
        string surfaceKey,
        List<SurfaceFrameIssue> issues,
        out string? firstDrop)
    {
        firstDrop = null;
        if (layers is null || layers.Count == 0) return Array.Empty<SurfaceDrawStep>();

        var ordered = OrderLayers(layers);
        var steps = new List<SurfaceDrawStep>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var layer = ordered[i];
            var op = layer.Op;

            // 背板缺失是事实层的降级前提：模糊先按**计划级**回退表换手段（Blur→Tint、Image→Overlay），
            // 换不了才丢弃（禁执行器临时决定）。回退表属于计划策略，不塞进载体能力集：
            // 能力只回答「载体能兑现哪些算子」，来源有无由本方法的 backdropAvailable 回答。
            if ((op is SurfaceDrawOp.Blur or SurfaceDrawOp.Image) && !backdropAvailable)
            {
                issues.Add(new SurfaceFrameIssue("backdrop-unavailable", surfaceKey + ":" + layer.LayerId, subject));
                if (!BackdropFallbacks.TryGetValue(op, out var substituted)
                    || !capability.Supports(substituted))
                {
                    firstDrop ??= "backdrop-unavailable";
                    continue;
                }

                issues.Add(new SurfaceFrameIssue(
                    "op-downgrade", surfaceKey + ":" + layer.LayerId + ":" + op + "->" + substituted, subject));
                steps.Add(SurfaceDrawStep.Create(substituted, layer.LayerId, layer.Params, layer.Opacity));
                continue;
            }

            if (capability.Supports(op))
            {
                steps.Add(SurfaceDrawStep.Create(op, layer.LayerId, layer.Params, layer.Opacity));
                continue;
            }

            if (capability.TryFallback(op, out var fallback))
            {
                issues.Add(new SurfaceFrameIssue(
                    "op-downgrade", surfaceKey + ":" + layer.LayerId + ":" + op + "->" + fallback, subject));
                steps.Add(SurfaceDrawStep.Create(fallback, layer.LayerId, layer.Params, layer.Opacity));
                continue;
            }

            issues.Add(new SurfaceFrameIssue(
                "op-dropped", surfaceKey + ":" + layer.LayerId + ":" + op, subject));
            firstDrop ??= "op-dropped:" + op;
        }

        return steps;
    }

    /// <summary>
    /// 计划级回退表：背板不可采样时，需要背板的算子换手段（与旧 <c>SurfaceOpCapability.NoBackdrop</c> 同表）。
    /// <para>回退属于「计划策略」，不再由载体能力集携带；能力集只表达载体能兑现哪些算子。</para>
    /// </summary>
    private static readonly IReadOnlyDictionary<SurfaceDrawOp, SurfaceDrawOp> BackdropFallbacks =
        new Dictionary<SurfaceDrawOp, SurfaceDrawOp>
        {
            [SurfaceDrawOp.Blur] = SurfaceDrawOp.Tint,
            [SurfaceDrawOp.Image] = SurfaceDrawOp.Overlay,
        };

    /// <summary>层定序：<c>(Depth, 声明序)</c>；禁按材质名/族分支。</summary>
    /// <param name="layers">层事实。</param>
    private static List<SurfaceLayerPlanInput> OrderLayers(IReadOnlyList<SurfaceLayerPlanInput> layers)
    {
        var indexed = new List<(SurfaceLayerPlanInput Layer, int Index)>(layers.Count);
        for (var i = 0; i < layers.Count; i++)
        {
            indexed.Add((layers[i], i));
        }

        indexed.Sort(static (a, b) =>
        {
            var byDepth = a.Layer.Depth.CompareTo(b.Layer.Depth);
            return byDepth != 0 ? byDepth : a.Index.CompareTo(b.Index);
        });

        var ordered = new List<SurfaceLayerPlanInput>(indexed.Count);
        for (var i = 0; i < indexed.Count; i++) ordered.Add(indexed[i].Layer);
        return ordered;
    }

    /// <summary>面定序：<c>(Depth, 声明序)</c>（同为稳定序，绘制序即声明语义）。</summary>
    /// <param name="faces">面事实。</param>
    private static List<SurfaceFacePlanInput> OrderFaces(IReadOnlyList<SurfaceFacePlanInput> faces)
    {
        var indexed = new List<(SurfaceFacePlanInput Face, int Index)>(faces.Count);
        for (var i = 0; i < faces.Count; i++)
        {
            indexed.Add((faces[i], i));
        }

        indexed.Sort(static (a, b) =>
        {
            var byDepth = a.Face.Depth.CompareTo(b.Face.Depth);
            return byDepth != 0 ? byDepth : a.Index.CompareTo(b.Index);
        });

        var ordered = new List<SurfaceFacePlanInput>(indexed.Count);
        for (var i = 0; i < indexed.Count; i++) ordered.Add(indexed[i].Face);
        return ordered;
    }
}

