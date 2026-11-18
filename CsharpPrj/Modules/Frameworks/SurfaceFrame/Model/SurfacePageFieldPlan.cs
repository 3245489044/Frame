#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 页场计划（整窗底层）：要么给 step，要么给原因（INV-1）。
/// </summary>
public sealed record SurfacePageFieldPlan
{
    private SurfacePageFieldPlan(int? clearArgb, IReadOnlyList<SurfaceDrawStep> steps, string reason)
    {
        ClearArgb = clearArgb;
        Steps = steps;
        Reason = reason;
    }

    /// <summary>清屏色（null ⇒ 不清屏，由第一步自行覆盖）。</summary>
    public int? ClearArgb { get; }

    /// <summary>页场步骤（固定序）。</summary>
    public IReadOnlyList<SurfaceDrawStep> Steps { get; }

    /// <summary>无步骤时的原因（有步骤时可为空串）。</summary>
    public string Reason { get; }

    /// <summary>唯一构造入口：空步骤必须给原因（INV-1）。</summary>
    /// <param name="clearArgb">清屏色（可空）。</param>
    /// <param name="steps">步骤（不可为 null；空集合需给原因）。</param>
    /// <param name="reason">原因（空步骤时必填）。</param>
    public static SurfacePageFieldPlan Create(
        int? clearArgb, IReadOnlyList<SurfaceDrawStep> steps, string? reason)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var effective = reason ?? string.Empty;
        if (steps.Count == 0 && effective.Length == 0)
        {
            throw new ArgumentException("页场无步骤时必须给出原因（INV-1：要么画、要么给原因）。", nameof(reason));
        }

        return new SurfacePageFieldPlan(clearArgb, steps, effective);
    }

    /// <summary>不产页场（显式原因）。</summary>
    /// <param name="reason">原因（不得为空）。</param>
    public static SurfacePageFieldPlan None(string reason)
        => Create(null, Array.Empty<SurfaceDrawStep>(), reason);
}
