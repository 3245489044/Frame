#nullable enable

using System.Collections.Generic;

namespace Modules.Gather;

/// <summary>聚拢执行轨迹事件类别（**唯一打点事件源**：只由 <see cref="GatherHub.GatherAsync"/> 产出）。</summary>
public enum GatherTraceKind
{
    /// <summary>进入阶段（对应 <c>gather.&lt;stage&gt;-begin</c>）。</summary>
    StageBegin,

    /// <summary>进入 need（对应 <c>gather.&lt;stage&gt;.&lt;domain&gt;-begin</c>）。</summary>
    NeedBegin,

    /// <summary>need 结束（对应 <c>gather.&lt;stage&gt;.&lt;domain&gt;</c>）。</summary>
    NeedEnd,

    /// <summary>阶段结束（对应 <c>gather.&lt;stage&gt;</c>）。</summary>
    StageEnd,
}

/// <summary>need 结局（与 <see cref="GatherStageResult"/> 同循环产出，禁二次推断）。</summary>
public enum GatherOutcome
{
    /// <summary>非 need 结束事件。</summary>
    None,

    /// <summary>实际取数成功。</summary>
    Gathered,

    /// <summary>复用上拍快照（未发起取数）。</summary>
    Reused,

    /// <summary>预算到期/取消，optional 降级为 null。</summary>
    Degraded,

    /// <summary>取数抛异常（异常照常穿透）。</summary>
    Failed,
}

/// <summary>
/// 一条聚拢轨迹事件（值类型，零分配）。
/// <para>纪律：生产点唯一 = <see cref="GatherHub.GatherAsync"/>；宿主/领域只消费，不自行补打点。</para>
/// </summary>
public readonly record struct GatherTraceEvent(
    GatherTraceKind Kind,
    string Stage,
    string? Domain,
    long ElapsedMs,
    GatherOutcome Outcome = GatherOutcome.None,
    IReadOnlyList<string>? Degraded = null);
