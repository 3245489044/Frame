using System;

namespace Modules.Governance;

/// <summary>准入模式（shadow = 只记账可见化；enforce = 按原因码拒绝）。</summary>
public enum AdmissionMode
{
    Shadow = 0,
    Enforce = 1,
}

/// <summary>准入种类受控词（与 ResourceKeys 分离：kind 是「做什么」，resource 是「花什么」）。</summary>
public static class AdmissionKinds
{
    public const string LlmChat = "llm.chat";
    public const string ToolCall = "tool.call";
    public const string AgentDelegate = "agent.delegate";
    public const string SignalDispatch = "signal.dispatch";
    public const string TriggerFire = "trigger.fire";
}

/// <summary>准入原因码受控词（唯一字符串单源；日志/账本/回执共用）。</summary>
public static class AdmissionCodes
{
    public const string TicketMissing = "ticket-missing";
    public const string CounterInvalid = "counter-invalid";
    public const string DepthExceeded = "depth-exceeded";
    public const string NodesExhausted = "nodes-exhausted";
    public const string DeadlineExceeded = "deadline-exceeded";
    public const string BudgetDenied = "budget-denied";
    public const string DuplicateSuppressed = "duplicate-suppressed";
    public const string PhaseDenied = "phase-denied";
}

/// <summary>
/// 一次准入请求（结构事实；不含动机/收益等执行者叙述）。
/// </summary>
/// <param name="Kind">准入种类（<see cref="AdmissionKinds"/>）。</param>
/// <param name="Ticket">执行凭证（可空 ⇒ 拒绝；shadow 下只记账）。</param>
/// <param name="LogicalKey">幂等逻辑键（可空 = 不做重复抑制）。</param>
/// <param name="Resource">计量资源（<see cref="ResourceKeys"/>）。</param>
/// <param name="Estimated">预留量（缺省 1）。</param>
/// <param name="ScopeId">计量作用域键（可空 = 内核当前 ambient 作用域）。</param>
/// <param name="Phase">施工相位（可空 = 不校验；受控词见 project §1.10）。</param>
public sealed record AdmissionRequest(
    string Kind,
    ExecutionTicket? Ticket,
    string? LogicalKey,
    string Resource,
    long Estimated = 1,
    string? ScopeId = null,
    string? Phase = null);

/// <summary>准入裁决（纯值）。<see cref="Observed"/> = 本次为 shadow 记账（未真正拒绝）。</summary>
public sealed record AdmissionDecision(
    bool Allowed,
    bool Observed,
    string? ReasonCode,
    string? LogicalKey,
    LimitDecision? Limit)
{
    /// <summary>
    /// 是否真正阻断调用（enforce 拒绝）。shadow 拒绝 = <c>Allowed=false ∧ Observed=true</c> ⇒ 不阻断。
    /// <para>调用方唯一判据：只看 <see cref="Allowed"/> 会把 shadow 拒绝当失败（账实不符），只看本属性才能区分两种拒绝。</para>
    /// </summary>
    public bool Blocked => !Allowed && !Observed;

    /// <summary>放行。</summary>
    public static AdmissionDecision Admit(string? logicalKey, LimitDecision? limit)
        => new(true, false, null, logicalKey, limit);

    /// <summary>拒绝（原因码为受控词）。</summary>
    public static AdmissionDecision Deny(string reasonCode, string? logicalKey, bool observed = false)
        => new(false, observed, reasonCode, logicalKey, null);
}
