#nullable enable

using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 逐面结论（**一类事实一份**）：一个 (视图, 槽) 最终画成什么、能不能画、为什么不能。
/// <para>四载体只读本对象，不再各自 <c>FindMaterial</c> 之后自判；构建点唯一 = <see cref="SurfaceFaceResolutionTable.Build"/>。</para>
/// </summary>
/// <param name="View">表面视图键（同一槽在不同视图可映射不同材质，故必须带视图消歧）。</param>
/// <param name="Slot">面/槽名。</param>
/// <param name="Source">声明解析出的材质（落笔用；与 <c>SurfacePlanBundle.FindMaterial</c> 同源）。</param>
/// <param name="Plan">解释器产物（档位/算子/值/降级；唯一）。</param>
/// <param name="Reason">总原因（无降级 = 空串）。</param>
public sealed record SurfaceFaceResolution(
    string View,
    string Slot,
    ResolvedMaterial Source,
    SurfaceMaterialPlan Plan,
    string Reason);

