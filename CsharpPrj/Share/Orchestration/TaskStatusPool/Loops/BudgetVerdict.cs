using System;

namespace Share.TaskStatusPool.Loops;

/// <summary>
/// 预算终止裁决（决策 + 失败事实）—— <c>budgetTerminate</c> 的唯一返回类型。
/// <para>E-11：引擎不再自行编造 <see cref="FailureCodes.Unresolved"/>；给出 Abort / Timeout / TripTerminated
/// 这类失败侧终态时，失败事实必须由调用方一并提供（构造期校验，不可表示"Abort 却没有原因"）。</para>
/// <para>命名注意：与已删除的 <c>Operation.LoopFoldMethod.Termination.TerminationVerdict</c>（决策 + Reason + 证据）
/// 不同域，故意不复用旧名。</para>
/// </summary>
public readonly record struct BudgetVerdict
{
    private BudgetVerdict(LoopDecision decision, Failure? failure)
    {
        Decision = decision;
        Failure = failure;
    }

    /// <summary>终止决策（Continue = 继续推进）。</summary>
    public LoopDecision Decision { get; }

    /// <summary>失败事实（失败侧终态必非 null；成功/继续为 null）。</summary>
    public Failure? Failure { get; }

    /// <summary>是否预算终止终态（TS/TO/TM/Complete/Abort）。</summary>
    public bool IsTerminal => DecisionTerminals.IsTerminal(Decision);

    /// <summary>继续推进。</summary>
    public static BudgetVerdict Continue => new(LoopDecision.Continue, null);

    /// <summary>成功收敛（默认 TS）；不携带失败事实。失败侧终态必须走 Aborted/TimedOut/Tripped。</summary>
    public static BudgetVerdict Completed(LoopDecision decision = LoopDecision.Success)
        => decision is LoopDecision.Abort or LoopDecision.Timeout or LoopDecision.TripTerminated
            ? throw new ArgumentOutOfRangeException(
                nameof(decision),
                decision,
                "Completed 只接受成功/非失败决策：失败侧终态请用 Aborted/TimedOut/Tripped（必须携带 Failure）。")
            : new(decision, null);

    /// <summary>预算/轮次/墙钟耗尽（TO）——必须携带失败事实。</summary>
    public static BudgetVerdict TimedOut(Failure failure)
        => new(LoopDecision.Timeout, failure);

    /// <summary>熔断终止（TM）——必须携带失败事实。</summary>
    public static BudgetVerdict Tripped(Failure failure)
        => new(LoopDecision.TripTerminated, failure);

    /// <summary>失败终止（Abort）——必须携带失败事实。</summary>
    public static BudgetVerdict Aborted(Failure failure)
        => new(LoopDecision.Abort, failure);

    /// <summary>
    /// 从既有决策构造：Abort / Timeout / TripTerminated 必须给出 <paramref name="failure"/>，
    /// 否则抛（禁止把"没有原因"重新压平成 UNRESOLVED）。
    /// </summary>
    public static BudgetVerdict FromDecision(LoopDecision decision, Failure? failure = null)
    {
        var requiresFailure = decision is LoopDecision.Abort or LoopDecision.Timeout or LoopDecision.TripTerminated;
        if (requiresFailure && failure is null)
            throw new ArgumentNullException(
                nameof(failure),
                $"终止决策 {decision} 必须携带 Failure：引擎不再代为编造 UNRESOLVED。");
        return new BudgetVerdict(decision, failure);
    }
}
