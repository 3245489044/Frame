#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 一帧的完整绘制计划（**载体无关的唯一真相**）：页场 + 逐面步骤 + 问题 + 指纹。
/// <para>GDI / CSS / 引擎都退化为它的执行器；执行器内禁止再判材质/档位/能力。</para>
/// </summary>
public sealed record SurfaceFramePlan
{
    private SurfaceFramePlan(
        string carrier,
        string view,
        SurfaceDipSize viewportDip,
        SurfacePageFieldPlan pageField,
        IReadOnlyList<SurfaceFaceDrawPlan> faces,
        IReadOnlyList<SurfaceFrameIssue> issues,
        string fingerprint)
    {
        Carrier = carrier;
        View = view;
        ViewportDip = viewportDip;
        PageField = pageField;
        Faces = faces;
        Issues = issues;
        Fingerprint = fingerprint;
    }

    /// <summary>载体 id（winforms / html / engine…）。</summary>
    public string Carrier { get; }

    /// <summary>表面视图键。</summary>
    public string View { get; }

    /// <summary>视口（DIP）。</summary>
    public SurfaceDipSize ViewportDip { get; }

    /// <summary>页场计划。</summary>
    public SurfacePageFieldPlan PageField { get; }

    /// <summary>逐面计划（固定序 = 绘制序）。</summary>
    public IReadOnlyList<SurfaceFaceDrawPlan> Faces { get; }

    /// <summary>帧级问题（能力降级/缺料等；不参与「有没有画」的判定）。</summary>
    public IReadOnlyList<SurfaceFrameIssue> Issues { get; }

    /// <summary>规范序指纹（合成必要性键；唯一计算点 = <see cref="SurfaceFramePlanFingerprint"/>）。</summary>
    public string Fingerprint { get; }

    /// <summary>唯一构造入口（指纹在此一次性算出，禁外部传入）。</summary>
    public static SurfaceFramePlan Create(
        string? carrier,
        string? view,
        SurfaceDipSize viewportDip,
        SurfacePageFieldPlan pageField,
        IReadOnlyList<SurfaceFaceDrawPlan> faces,
        IReadOnlyList<SurfaceFrameIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(pageField);
        ArgumentNullException.ThrowIfNull(faces);
        ArgumentNullException.ThrowIfNull(issues);

        var effectiveCarrier = carrier ?? string.Empty;
        var effectiveView = view ?? string.Empty;
        var fingerprint = SurfaceFramePlanFingerprint.Compute(
            effectiveCarrier, effectiveView, viewportDip, pageField, faces, issues);
        return new SurfaceFramePlan(
            effectiveCarrier, effectiveView, viewportDip, pageField, faces, issues, fingerprint);
    }
}
