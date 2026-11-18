#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 一帧的计划输入（**载体无关**）：帧身份 + 视口 + 页场事实 + 逐面事实 + 载体能力。
/// <para>本类型之下不含任何载体类型（无 System.Drawing / CSS / 引擎类型）：转换只在载体侧工厂发生。</para>
/// </summary>
/// <param name="Carrier">载体 id（winforms / html / engine…）。</param>
/// <param name="View">表面视图键。</param>
/// <param name="ViewportDip">视口（DIP）。</param>
/// <param name="PageField">页场事实。</param>
/// <param name="Faces">逐面事实（声明序；Planner 按 Depth 稳定定序）。</param>
/// <param name="Capability">载体能力集。</param>
public sealed record SurfaceFramePlanRequest(
    string Carrier,
    string View,
    SurfaceDipSize ViewportDip,
    SurfacePageFieldPlanInput PageField,
    IReadOnlyList<SurfaceFacePlanInput> Faces,
    SurfaceOpCapability Capability)
{
    /// <summary>校验并返回本请求（空集合与空能力视为编程错误）。</summary>
    public SurfaceFramePlanRequest Validated()
    {
        ArgumentNullException.ThrowIfNull(PageField);
        ArgumentNullException.ThrowIfNull(Faces);
        ArgumentNullException.ThrowIfNull(Capability);
        return this;
    }
}
