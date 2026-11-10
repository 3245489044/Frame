using System;
using System.Threading;

namespace CallCenter.Core.Tools;

/// <summary>
/// 一次工具调用的进度证据（平台层中性值；不绑定 MCP SDK 类型）。
/// <para>进度只「续命」不改业务状态：同名阶段重复不推进（消费方按 Stage 去重记重复次数）。</para>
/// </summary>
/// <param name="Stage">阶段名（控制/输出阶段）。</param>
/// <param name="Percent">百分比（可空 = 未知进度）。</param>
/// <param name="Detail">明细（可空）。</param>
public sealed record ToolProgress(string Stage, int? Percent = null, string? Detail = null);

/// <summary>
/// 中性调用上下文（平台层唯一形态；零 Agent 依赖）——身份、截止、进度经此传递给可调用轨。
/// <para>
/// 纪律：<see cref="RunId"/>/<see cref="Round"/>/<see cref="TaskKey"/> 由**宿主**注入，工具 schema 不含这些字段；
/// 客户端/模型写入的身份一律不参与判定。
/// </para>
/// </summary>
/// <param name="CallId">调用键（跨层稳定）。</param>
/// <param name="RunId">所属 run（宿主注入）。</param>
/// <param name="Round">所属轮（1 基；0 = 未知——禁当"第 0 轮"消费）。</param>
/// <param name="TaskKey">任务键（宿主注入）。</param>
/// <param name="HistoryId">历史容器键（宿主注入）。</param>
/// <param name="WorkflowId">工作流端点命名空间（宿主注入）。</param>
/// <param name="DeadlineUtc">本调用绝对截止（单一来源：min(轮剩余, 请求, 通道 cap)）。</param>
/// <param name="Progress">进度出口（可空 = 不透传）。</param>
public sealed record ToolCallContext(
    string CallId,
    string? RunId = null,
    int Round = 0,
    string? TaskKey = null,
    string? HistoryId = null,
    string? WorkflowId = null,
    DateTimeOffset? DeadlineUtc = null,
    IProgress<ToolProgress>? Progress = null)
{
    /// <summary>委派深度（宿主经执行凭证投影；0 = 根，未知不参与判定）。</summary>
    public int Depth { get; init; }

    /// <summary>因果跳数（宿主经执行凭证投影；0 = 根）。</summary>
    public int Hop { get; init; }

    /// <summary>父任务键（环检测/取消传播用；根为 null）。</summary>
    public string? ParentTaskKey { get; init; }

    /// <summary>预算作用域键（跨线程显式传递，禁止依赖 ambient）。</summary>
    public string? BudgetScopeId { get; init; }
    /// <summary>空上下文（无身份/无截止/无进度）：仅用于历史入口，语义 = 未接线。</summary>
    public static ToolCallContext Empty { get; } = new(Guid.NewGuid().ToString("N"));

    /// <summary>是否已知所属轮（<see cref="Round"/> = 0 即未知；禁把未知当第 0 轮）。</summary>
    public bool HasRound => Round > 0;

    /// <summary>剩余时长（无截止 = <see cref="TimeSpan.MaxValue"/>）。</summary>
    public TimeSpan Remaining => DeadlineUtc is { } deadline
        ? deadline - DateTimeOffset.UtcNow
        : TimeSpan.MaxValue;
}
