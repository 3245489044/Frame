#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 一块面的绘制计划（纯数据）：**要么给 step，要么给原因**（INV-1，本次纯黑症状的结构解）。
/// <para>唯一构造入口 = <see cref="Create"/>；类型上不允许「既没 step 又没原因」的面存在。</para>
/// </summary>
public sealed record SurfaceFaceDrawPlan
{
    private SurfaceFaceDrawPlan(
        string slot,
        string cardKey,
        SurfaceDipRect boundsDip,
        SurfaceDipRect clipDip,
        float radiusDip,
        int depth,
        bool isGlass,
        string backdropKey,
        IReadOnlyList<SurfaceDrawStep> steps,
        string reason)
    {
        Slot = slot;
        CardKey = cardKey;
        BoundsDip = boundsDip;
        ClipDip = clipDip;
        RadiusDip = radiusDip;
        Depth = depth;
        IsGlass = isGlass;
        BackdropKey = backdropKey;
        Steps = steps;
        Reason = reason;
    }

    /// <summary>材质槽。</summary>
    public string Slot { get; }

    /// <summary>卡片键（宿主侧稳定 id）。</summary>
    public string CardKey { get; }

    /// <summary>面矩形（DIP；含外扩 pad）。</summary>
    public SurfaceDipRect BoundsDip { get; }

    /// <summary>裁剪矩形（DIP；父容器/视口交集）。</summary>
    public SurfaceDipRect ClipDip { get; }

    /// <summary>圆角半径（DIP）。</summary>
    public float RadiusDip { get; }

    /// <summary>层序（越大越靠上）。</summary>
    public int Depth { get; }

    /// <summary>本面是否为玻璃面（计划结论，执行器禁再判）。</summary>
    public bool IsGlass { get; }

    /// <summary>背板键（空串 = 本面不采样背板）。</summary>
    public string BackdropKey { get; }

    /// <summary>绘制步骤（固定序）。</summary>
    public IReadOnlyList<SurfaceDrawStep> Steps { get; }

    /// <summary>无步骤时的原因（有步骤时可为空串）。</summary>
    public string Reason { get; }

    /// <summary>唯一构造入口：空步骤必须给原因（INV-1）。</summary>
    public static SurfaceFaceDrawPlan Create(
        string slot,
        string cardKey,
        SurfaceDipRect boundsDip,
        SurfaceDipRect clipDip,
        float radiusDip,
        int depth,
        bool isGlass,
        string? backdropKey,
        IReadOnlyList<SurfaceDrawStep> steps,
        string? reason)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var effective = reason ?? string.Empty;
        if (steps.Count == 0 && effective.Length == 0)
        {
            throw new ArgumentException(
                "面 '" + (slot ?? string.Empty) + "/" + (cardKey ?? string.Empty) + "' 无步骤时必须给出原因（INV-1）。",
                nameof(reason));
        }

        return new SurfaceFaceDrawPlan(
            slot ?? string.Empty,
            cardKey ?? string.Empty,
            boundsDip,
            clipDip,
            radiusDip,
            depth,
            isGlass,
            backdropKey ?? string.Empty,
            steps,
            effective);
    }

    /// <summary>不产面（显式原因）。</summary>
    /// <param name="slot">材质槽。</param>
    /// <param name="cardKey">卡片键。</param>
    /// <param name="boundsDip">面矩形。</param>
    /// <param name="clipDip">裁剪矩形。</param>
    /// <param name="reason">原因（不得为空）。</param>
    public static SurfaceFaceDrawPlan None(
        string slot, string cardKey, SurfaceDipRect boundsDip, SurfaceDipRect clipDip, string reason)
        => Create(slot, cardKey, boundsDip, clipDip, 0f, 0, false, null, Array.Empty<SurfaceDrawStep>(), reason);
}
