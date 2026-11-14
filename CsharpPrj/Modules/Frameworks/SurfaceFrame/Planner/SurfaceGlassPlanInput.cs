#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 玻璃事实（计划输入）：是否玻璃面 + 背板键 + 已按载体能力归一的光学项。
/// <para>光学项为空 ⇒ 该面不产生玻璃专属步骤（模糊必须经能力协商，不能由执行器临时判断）。</para>
/// </summary>
/// <param name="IsGlass">本面是否玻璃面（宿主/槽裁决结论）。</param>
/// <param name="BackdropKey">背板键（空串 = 不采样背板）。</param>
/// <param name="OpticalOps">可用光学算子（已按载体能力归一）。</param>
public sealed record SurfaceGlassPlanInput(
    bool IsGlass,
    string BackdropKey,
    IReadOnlyList<SurfaceDrawOp> OpticalOps)
{
    /// <summary>非玻璃面（无背板、无光学项）。</summary>
    public static readonly SurfaceGlassPlanInput Opaque =
        new(false, string.Empty, Array.Empty<SurfaceDrawOp>());

    /// <summary>背板是否可采样（玻璃面且背板键非空）。</summary>
    public bool BackdropAvailable => IsGlass && BackdropKey.Length > 0;
}
