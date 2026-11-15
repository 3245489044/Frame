#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 页场计划输入（整窗底层）：清屏色 + 已解析层事实。
/// <para>无步骤时必须给出原因（INV-1）；<see cref="UnavailableReason"/> 非空表示页场本就不产。</para>
/// </summary>
/// <param name="ClearArgb">清屏色（null ⇒ 不清屏）。</param>
/// <param name="Layers">页场层事实（声明序）。</param>
/// <param name="UnavailableReason">页场不可产原因（非空 ⇒ 无步骤）。</param>
/// <param name="BackdropAvailable">页场层声明的背板是否可采样（与逐面同一事实位；关 ⇒ 模糊先降级）。</param>
public sealed record SurfacePageFieldPlanInput(
    int? ClearArgb,
    IReadOnlyList<SurfaceLayerPlanInput> Layers,
    string? UnavailableReason = null,
    bool BackdropAvailable = false)
{
    /// <summary>页场不产（显式原因）。</summary>
    /// <param name="reason">原因（不得为空）。</param>
    public static SurfacePageFieldPlanInput Unavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new SurfacePageFieldPlanInput(null, Array.Empty<SurfaceLayerPlanInput>(), reason);
    }
}
