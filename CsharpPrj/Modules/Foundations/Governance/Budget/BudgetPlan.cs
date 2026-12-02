using System;
using System.Collections.Generic;

namespace Modules.Governance;

/// <summary>预算维度（受控四类）：时间 / 调用 / 令牌 / 节点。领域只报维度，不各自解释计量单位。</summary>
public enum BudgetDimension
{
    Time = 0,
    Calls = 1,
    Tokens = 2,
    Nodes = 3,
}

/// <summary>
/// 预算边界受控词：一次超时/耗尽发生在哪一级作用域。
/// <para>领域（Agent / FileDriven）只上送边界 + 原因；是否合并执行属各自内核，不由本词表决定。</para>
/// </summary>
public enum BudgetBoundary
{
    Run = 0,
    Round = 1,
    Step = 2,
    Call = 3,
    Answer = 4,
    Session = 5,
    Handoff = 6,
    Command = 7,
    Store = 8,
}

/// <summary>边界 → 稳定线格式（错误码/账本/日志共用同一拼写）。</summary>
public static class BudgetBoundaries
{
    public static string Wire(BudgetBoundary boundary) => boundary switch
    {
        BudgetBoundary.Run => "run",
        BudgetBoundary.Round => "round",
        BudgetBoundary.Step => "step",
        BudgetBoundary.Call => "call",
        BudgetBoundary.Answer => "answer",
        BudgetBoundary.Session => "session",
        BudgetBoundary.Handoff => "handoff",
        BudgetBoundary.Command => "command",
        BudgetBoundary.Store => "store",
        _ => "unknown",
    };
}

/// <summary>
/// 额度声明（四类预算一次给全；<c>null</c> = 该维度不限）。
/// <para>纯值：计划期派生一次，运行期只读；不在执行路径逐处拼凑。</para>
/// </summary>
public readonly record struct BudgetLimits(
    TimeSpan? Time,
    long? Calls,
    long? Tokens,
    long? Nodes)
{
    /// <summary>全维度不限。</summary>
    public static BudgetLimits None => default;

    public bool IsUnlimited => Time is null && Calls is null && Tokens is null && Nodes is null;

    /// <summary>取某维度额度；时间维度以毫秒为计量单位（与 <see cref="ResourceKeys.WallMs"/> 同口径）。</summary>
    public long? For(BudgetDimension dimension) => dimension switch
    {
        BudgetDimension.Time => Time is { } t ? (long)t.TotalMilliseconds : null,
        BudgetDimension.Calls => Calls,
        BudgetDimension.Tokens => Tokens,
        BudgetDimension.Nodes => Nodes,
        _ => null,
    };

    /// <summary>结构校验：负额度在计划期即拒绝，不带入运行期。</summary>
    public void Validate()
    {
        if (Time is { } time && time < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(Time), time, "时间预算不能为负。");
        if (Calls is < 0) throw new ArgumentOutOfRangeException(nameof(Calls), Calls, "调用预算不能为负。");
        if (Tokens is < 0) throw new ArgumentOutOfRangeException(nameof(Tokens), Tokens, "令牌预算不能为负。");
        if (Nodes is < 0) throw new ArgumentOutOfRangeException(nameof(Nodes), Nodes, "节点预算不能为负。");
    }
}

/// <summary>
/// 计划期预算计划：挂在执行计划上（计划构建时一次派生），运行期由 <see cref="IBudgetGovernor"/> 结算。
/// <para><see cref="Total"/> 为总口径；<see cref="Boundaries"/> 提供按边界收窄（缺省回退总口径）。</para>
/// <para><see cref="DeadlineUtc"/> 为绝对截止（可空）；相对时间以 governor 起点换算。</para>
/// </summary>
public sealed record BudgetPlan(
    BudgetLimits Total,
    IReadOnlyDictionary<BudgetBoundary, BudgetLimits>? Boundaries = null,
    DateTimeOffset? DeadlineUtc = null,
    string? Source = null)
{
    /// <summary>无预算计划（全部不限）。</summary>
    public static BudgetPlan Unlimited { get; } = new(BudgetLimits.None, Source: "unlimited");

    /// <summary>取边界额度：边界已声明则用边界值，否则回退总口径。</summary>
    public BudgetLimits LimitsFor(BudgetBoundary boundary)
        => Boundaries is not null && Boundaries.TryGetValue(boundary, out var limits) ? limits : Total;

    /// <summary>结构校验（计划期一次）。</summary>
    public BudgetPlan Validate()
    {
        Total.Validate();
        if (Boundaries is not null)
        {
            foreach (var (_, limits) in Boundaries) limits.Validate();
        }

        return this;
    }
}

/// <summary>预算结算结果（统一口径）：完成 / 超时 / 取消 / 拒绝。</summary>
public enum OutcomeKind
{
    Completed = 0,
    Timeout = 1,
    Canceled = 2,
    Denied = 3,
}

/// <summary>
/// 预算/时限统一结局：超时只报「边界 + 领域原因」，不再由各调用点自造错误码。
/// <para><see cref="Reason"/> 保留领域内「为什么超时」；<see cref="Code"/> 为稳定线格式，供日志/结果契约消费。</para>
/// </summary>
public readonly record struct Outcome(OutcomeKind Kind, BudgetBoundary Boundary, string Reason)
{
    /// <summary>超时唯一工厂：<c>Outcome.Timeout(boundary, reason)</c>。</summary>
    public static Outcome Timeout(BudgetBoundary boundary, string? reason = null)
        => new(OutcomeKind.Timeout, boundary, reason ?? string.Empty);

    /// <summary>预算拒绝（非超时；如预留不足）。</summary>
    public static Outcome Denied(BudgetBoundary boundary, string? reason = null)
        => new(OutcomeKind.Denied, boundary, reason ?? string.Empty);

    /// <summary>正常完成。</summary>
    public static Outcome Completed(BudgetBoundary boundary)
        => new(OutcomeKind.Completed, boundary, string.Empty);

    /// <summary>取消（与超时可区分）。</summary>
    public static Outcome Canceled(BudgetBoundary boundary, string? reason = null)
        => new(OutcomeKind.Canceled, boundary, reason ?? string.Empty);

    public bool IsTimeout => Kind == OutcomeKind.Timeout;

    /// <summary>稳定错误码（超时 = <c>timeout.&lt;boundary&gt;</c>）。</summary>
    public string Code => Kind switch
    {
        OutcomeKind.Timeout => $"timeout.{BudgetBoundaries.Wire(Boundary)}",
        OutcomeKind.Denied => $"budget.denied.{BudgetBoundaries.Wire(Boundary)}",
        OutcomeKind.Canceled => $"canceled.{BudgetBoundaries.Wire(Boundary)}",
        _ => $"completed.{BudgetBoundaries.Wire(Boundary)}",
    };
}
