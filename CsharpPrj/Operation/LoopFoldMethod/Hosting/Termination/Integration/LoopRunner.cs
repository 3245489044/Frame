using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;
using Share.TaskStatusPool.Loops;

namespace Operation.LoopFoldMethod.Termination;

/// <summary>
/// 循环运行器（复用 <see cref="SnapshotDrivenLoopEngine{TState,TResult}"/>，不另写 while）。
/// <para>终止语义唯一权威是 <see cref="TerminationPolicy"/>（Share.TaskStatusPool.Loops）：本类只把
/// 结构事实（轮次 / 墙钟 / 不可容忍失败）翻译成 <see cref="TerminationInputs"/>，不再持有第二套策略链，
/// 也不再自记账「同指纹轮数 / 空转轮数」（空转不产生终止，见 AX.MacroMicroSeparation / TH-16）。</para>
/// <para>探索终止（取消令牌 / 宿主关闭）走 <c>externalTerminate</c>；预算裁决只走 <c>budgetTerminate</c>
/// （AX.TerminationBipartition：两类终止不得互相落域）。</para>
/// </summary>
public sealed class LoopRunner<TState, TResult>
{
    /// <summary>
    /// 运行有界循环。
    /// </summary>
    /// <param name="initialState">初始状态。</param>
    /// <param name="execute">单轮执行体。</param>
    /// <param name="next">状态转移（读产物 → 下一状态）。</param>
    /// <param name="scope">终止作用域（预算上限 / 强制退出 / 强制中止回调）。</param>
    /// <param name="maxRounds">轮次上限（必须为正）。</param>
    /// <param name="fatal">结构事实：该状态下是否已出现不可容忍失败；返回非 null 即熔断（TripTerminated）。
    /// 不提供 = 不声明失败熔断预算（不会把「未知」当成「否」）。</param>
    /// <param name="probe">宿主事实探针（是否已关闭）。</param>
    /// <param name="observer">终止观测端口（可选）。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<LoopRunResult<TState, TResult>> RunAsync(
        TState initialState,
        Func<TState, CancellationToken, Task<TResult>> execute,
        Func<TState, TResult, CancellationToken, Task<TState>> next,
        TerminationScope scope,
        int maxRounds,
        Func<TState, Failure?>? fatal = null,
        ITerminationProbe? probe = null,
        ITerminationObserver? observer = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(scope);
        if (maxRounds <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxRounds), "轮次上限须为正（无界循环禁入）。");
        // int.MaxValue 是框架自己的「无界」哨兵（与 FoldBudget.Unlimited 同值）：形式上设了上限、事实上无界，构造期拒收。
        if (maxRounds == int.MaxValue)
            throw new ArgumentOutOfRangeException(
                nameof(maxRounds),
                maxRounds,
                "轮次上限不接受无界哨兵 int.MaxValue（与 FoldBudget.Unlimited 同值，等于事实无界）：请给有限轮次；长跑请用可观测的有限轮次 + 外部墙钟/取消。");

        var roundCount = 0;
        var hostClosed = false;
        var terminatedByPolicy = false;
        var policyDecision = LoopDecision.Continue;
        Failure? policyFailure = null;

        Func<TState, CancellationToken, Task<bool>> externalTerminate = (_, _) =>
        {
            if (probe?.IsHostClosed != true) return Task.FromResult(false);
            hostClosed = true;
            return Task.FromResult(true);
        };

        BudgetVerdict BudgetTerminate(TState state)
        {
            var failure = fatal?.Invoke(state);
            var inputs = new TerminationInputs(
                Round: roundCount,
                MaxRounds: maxRounds,
                WallMs: (long)scope.Elapsed.TotalMilliseconds,
                MaxWallMs: scope.Budget.Total is { } total ? (long)total.TotalMilliseconds : 0,
                Halted: failure is not null);

            if (!TerminationPolicy.ShouldTerminate(inputs, out var decision))
                return BudgetVerdict.Continue;

            // E-11：失败事实由本层给出具体码（轮次 / 墙钟 / 熔断各自可辨），不再统一压平成 UNRESOLVED。
            var fact = failure ?? (decision switch
            {
                LoopDecision.Timeout when inputs.MaxWallMs > 0 && inputs.WallMs >= inputs.MaxWallMs
                    => Failure.Domain(FailureCodes.Timeout, $"墙钟预算耗尽（{inputs.WallMs}/{inputs.MaxWallMs}ms）。"),
                LoopDecision.Timeout
                    => Failure.Domain(FailureCodes.NoProgress, $"达到轮次上限 {maxRounds} 仍未产生终态。"),
                LoopDecision.TripTerminated
                    => Failure.Domain(FailureCodes.ExecutionFailure, "终止策略判定熔断，但未提供失败事实。"),
                LoopDecision.Abort
                    => Failure.Domain(FailureCodes.Unresolved, "终止策略判定 Abort，但未提供失败事实。"),
                _ => null,
            });

            terminatedByPolicy = true;
            policyDecision = decision;
            policyFailure = fact;
            return BudgetVerdict.FromDecision(decision, fact);
        }

        var engine = new SnapshotDrivenLoopEngine<TState, TResult>();
        var snapshot = await engine.RunAsync(
            initialState: initialState,
            execute: execute,
            next: async (state, roundResult, token) =>
            {
                var advanced = await next(state, roundResult, token).ConfigureAwait(false);
                roundCount++;
                return advanced;
            },
            maxRounds: maxRounds,
            ct: ct,
            externalTerminate: externalTerminate,
            budgetTerminate: BudgetTerminate).ConfigureAwait(false);

        TerminationReason reason;
        LoopDecision decision;
        Failure? failure;
        string? evidence;

        if (terminatedByPolicy)
        {
            decision = policyDecision;
            reason = TerminationReasonMapping.FromLoopDecision(decision);
            failure = policyFailure ?? snapshot.Failure;
            evidence = failure?.ToString() ?? $"终止策略裁决 {decision}。";
        }
        else if (hostClosed)
        {
            // E-09：探索终止不得报 Continue（决策域不承载原因）；Abort 是失败侧终态，Reason 区分宿主关闭。
            decision = LoopDecision.Abort;
            reason = TerminationReason.HostClosed;
            failure = snapshot.Failure;
            evidence = "宿主关闭（探索终止）。";
        }
        else if (snapshot.TerminatedByExternal)
        {
            decision = LoopDecision.Abort;
            reason = TerminationReason.Cancelled;
            failure = snapshot.Failure;
            evidence = snapshot.Failure?.Message ?? "外部取消（探索终止）。";
        }
        else
        {
            decision = snapshot.FinalDecision;
            reason = TerminationReasonMapping.FromLoopDecision(decision);
            failure = snapshot.Failure;
            evidence = snapshot.Failure?.Message ?? $"引擎终态 {snapshot.FinalVerdict}。";
        }

        var outcome = TerminationReasonMapping.ToOutcome(reason, evidence);
        if (outcome.IsSuccess)
            scope.Complete();
        else if (!scope.IsTerminated)
            scope.Terminate(reason, evidence);

        if (scope.IsTerminated && scope.Request is { } request)
            observer?.OnTerminated(request);

        return new LoopRunResult<TState, TResult>(
            snapshot.FinalState,
            snapshot.Rounds.Select(round => round.Result).ToArray(),
            decision,
            reason,
            outcome,
            evidence,
            snapshot.TotalDuration,
            failure);
    }
}
