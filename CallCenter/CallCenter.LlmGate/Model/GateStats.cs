using System.Collections.Generic;
namespace CallCenter.LlmGate.Model;

/// <summary>当日统计（读模型快照）。金额/ token 仅对已知值求和，未知单列计数，禁当 0。</summary>
public sealed record GateStats(
    string Day,
    int Calls,
    int Success,
    int Failure,
    int Denied,
    int Pending,
    long? Tokens,
    decimal? Costs,
    int UnknownCosts,
    long Dropped,
    string? TopFingerprint,
    int TopFingerprintCount)
{
    /// <summary>按 CallKind 聚合的当日调用量/成本；未知成本单列计数，不当作 0。</summary>
    public IReadOnlyDictionary<string, GateCallKindStat>? ByCallKind { get; init; }
}

public sealed record GateCallKindStat(
    int Calls,
    long? Tokens,
    decimal? Costs,
    int UnknownCosts);

/// <summary>待审批列表项（只读快照）。</summary>
public sealed record PendingView(
    string CallId,
    DateTimeOffset StartedAt,
    string ClientId,
    string? SessionId,
    string? TaskKey,
    string? Model,
    decimal? EstimatedCostUsd,
    string? RuleId,
    string ReasonCode,
    string Fingerprint);

/// <summary>门事件（Halt/Resume 审计可见）。</summary>
public sealed record GateEvent(
    string EventKind,
    DateTimeOffset At,
    string? Reason,
    string Mode);

/// <summary>门配置公告（状态栏展示用）。</summary>
public sealed record GateStatus(
    string Mode,
    string Listen,
    string Upstream,
    bool Halted,
    string? HaltReason,
    DateTimeOffset StartedAt,
    string? ConfigPath,
    string Version);

/// <summary>配额快照（preflight 只读面）：每次使用（use）额度为唯一阻断依据；今日统计仅观测。</summary>
public sealed record GateQuotaView(
    string Day,
    string Mode,
    bool Halted,
    string? HaltReason,
    int CallsPerMinute,
    long DailyTokensLimit,
    long? DailyTokensUsed,
    long RemainingDailyTokens,
    decimal DailyCostUsdLimit,
    decimal? DailyCostUsdUsed,
    decimal RemainingDailyCostUsd,
    decimal SessionCostUsdLimit,
    decimal TaskCostUsdLimit,
    int Pending,
    int UnknownCosts,
    long TaskTokensLimit = 0,
    long? TaskTokensUsed = null,
    string Auth = "none",
    string Upstream = "",
    IReadOnlyList<string>? UnknownCostCallIds = null,
    string? IdentitySource = null,
    string? TaskKey = null,
    long? TaskTokensRemaining = null,
    decimal? TaskCostUsdUsed = null,
    decimal? TaskCostUsdRemaining = null,
    string? RunId = null,
    long UseTokensLimit = 0,
    long? UseTokensUsed = null,
    long? UseTokensRemaining = null,
    decimal UseCostUsdLimit = 0m,
    decimal? UseCostUsdUsed = null,
    decimal? UseCostUsdRemaining = null,
    long? TodayTokensUsed = null,
    decimal? TodayCostUsdUsed = null,
    bool UseKeyRequired = true);
