#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 一块面的计划输入（载体无关）：几何 + 已解析层事实 + 玻璃事实。
/// <para><see cref="UnavailableReason"/> 非空 ⇒ 计划直接产「无步骤 + 原因」面（INV-1），
/// 例如材质缺失；不得由 Planner 猜测一层兜底材质。</para>
/// </summary>
/// <param name="Slot">材质槽。</param>
/// <param name="CardKey">卡片键（宿主侧稳定 id）。</param>
/// <param name="BoundsDip">面矩形（DIP，含外扩 pad）。</param>
/// <param name="ClipDip">裁剪矩形（DIP）。</param>
/// <param name="RadiusDip">圆角半径（DIP）。</param>
/// <param name="Depth">层序（越大越靠上）。</param>
/// <param name="Glass">玻璃事实。</param>
/// <param name="Layers">材质层事实（声明序）。</param>
/// <param name="LayerIssues">层投影问题（稳定码；由 Planner 汇总为帧级问题）。</param>
/// <param name="UnavailableReason">面级不可产原因（非空 ⇒ 无步骤）。</param>
public sealed record SurfaceFacePlanInput(
    string Slot,
    string CardKey,
    SurfaceDipRect BoundsDip,
    SurfaceDipRect ClipDip,
    float RadiusDip,
    int Depth,
    SurfaceGlassPlanInput Glass,
    IReadOnlyList<SurfaceLayerPlanInput> Layers,
    IReadOnlyList<string>? LayerIssues = null,
    string? UnavailableReason = null)
{
    /// <summary>本面是否玻璃面（计划结论，执行器禁再判）。</summary>
    public bool IsGlass => Glass.IsGlass;

    /// <summary>背板键（空串 = 不采样背板）。</summary>
    public string BackdropKey => Glass.BackdropKey;

    /// <summary>不可产面（显式原因，INV-1）。</summary>
    /// <param name="slot">材质槽。</param>
    /// <param name="cardKey">卡片键。</param>
    /// <param name="boundsDip">面矩形。</param>
    /// <param name="clipDip">裁剪矩形。</param>
    /// <param name="depth">层序。</param>
    /// <param name="glass">玻璃事实。</param>
    /// <param name="reason">原因（不得为空）。</param>
    public static SurfaceFacePlanInput Unavailable(
        string slot,
        string cardKey,
        SurfaceDipRect boundsDip,
        SurfaceDipRect clipDip,
        int depth,
        SurfaceGlassPlanInput glass,
        string reason)
    {
        if (string.IsNullOrEmpty(reason))
        {
            throw new ArgumentException("不可产面必须给出原因（INV-1）。", nameof(reason));
        }

        return new SurfaceFacePlanInput(
            slot, cardKey, boundsDip, clipDip, 0f, depth, glass,
            Array.Empty<SurfaceLayerPlanInput>(), Array.Empty<string>(), reason);
    }
}
