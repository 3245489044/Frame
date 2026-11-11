using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;
using Operation.LoopFoldMethod.Contracts;
using Operation.LoopFoldMethod.Routing;
using Operation.LoopFoldMethod.Termination;
using Share.TaskStatusPool.Loops;

namespace Operation.LoopFoldMethod.Core;

/// <summary>
/// 脊柱管道默认实现 —— 泛型固定推进器。每轮沿 <see cref="SpinalStageOrder.Fixed"/> 顺序推进已注册作用点；
/// 首个 <see cref="ActionPoint{TState}.RunAsync"/> 的 handler 就此收敛（yield 终态）则停止推进该轮。
/// 底层 while 复用 <see cref="SnapshotDrivenLoopEngine{TState,TResult}"/>（TH-12 单一实现），
/// 预算终止经宿主 <c>budgetTerminate</c> 谓词（可回退到宿主状态承载的权威判定）；取消 = 探索终止（外置）。
/// 固定层独占：阶段顺序 / 有界 / 收敛；自由层经 Router 每级分发。
/// </summary>
/// <typeparam name="TState">状态点类型。</typeparam>
/// <typeparam name="TResult">收敛结果类型（宿主收敛器产出）。</typeparam>
public sealed class SpinalPipeline<TState, TResult> : ISpinalPipeline<TState, TResult>
{
    private readonly IReadOnlyList<ActionPoint<TState>> _points;
    private readonly Func<TState, BudgetVerdict>? _budgetTerminate;
    private readonly Func<TState, LoopDecision, int, TResult> _converge;
    private readonly TerminationScope? _scope;
    private readonly int _maxRounds;

    /// <summary>
    /// 构造固定脊柱。
    /// </summary>
    /// <param name="routers">八作用点逐级路由（键 = 固定阶段；未注册的阶段在管道中空转，顺序仍按 <c>SpinalStageOrder.Fixed</c> 保持）。</param>
    /// <param name="budgetTerminate">预算终止裁决（引擎内，可判定；返回终态则 break，失败侧终态须自带 Failure）。默认 null = 不内置预算终止。</param>
    /// <param name="converge">收敛器：由最终状态 + 终态决策 + 已执行轮数产出 <typeparamref name="TResult"/>。</param>
    /// <param name="stageTimeout">单级作用点有界守卫超时（可选；0 = 仅协作取消）。</param>
    /// <param name="scope">可选终止作用域（令牌贯穿各级与底层循环；强制退出可立即短路）。</param>
    /// <param name="maxRounds">轮次硬上限（默认 1 = 单次执行；&lt;=0 抛）。</param>
    public SpinalPipeline(
        IReadOnlyDictionary<ActionStageId, IActionRouter<TState>> routers,
        Func<TState, BudgetVerdict>? budgetTerminate = null,
        Func<TState, LoopDecision, int, TResult>? converge = null,
        TimeSpan? stageTimeout = null,
        TerminationScope? scope = null,
        int maxRounds = 1)
    {
        ArgumentNullException.ThrowIfNull(routers);
        if (maxRounds <= 0) throw new ArgumentOutOfRangeException(nameof(maxRounds), "轮次上限须为正（无界循环禁入）。");
        // int.MaxValue 是框架自己的「无界」哨兵（与 FoldBudget.Unlimited 同值）：形式上设了上限、事实上无界，构造期拒收。
        if (maxRounds == int.MaxValue)
            throw new ArgumentOutOfRangeException(
                nameof(maxRounds),
                maxRounds,
                "轮次上限不接受无界哨兵 int.MaxValue（与 FoldBudget.Unlimited 同值，等于事实无界）：请给有限轮次；长跑请用可观测的有限轮次 + 外部墙钟/取消。");
        _converge = converge
            ?? throw new ArgumentNullException(nameof(converge), "固定脊柱需宿主提供收敛器（converge）以产出 TResult。");
        // 无默认 Continue：未注入谓词时由引擎轮次上限兜底（无界循环不可表达）。
        _budgetTerminate = budgetTerminate;
        _maxRounds = maxRounds;

        // 按固定顺序把「已注册路由的作用点」排成推进序列（顺序不可改）。
        var points = new List<ActionPoint<TState>>();
        foreach (var stage in SpinalStageOrder.Fixed)
        {
            if (routers.TryGetValue(stage, out var router))
                points.Add(new ActionPoint<TState>(stage, router, stageTimeout, scope));
        }
        _points = points;
        _scope = scope;
    }

    /// <inheritdoc />
    public async Task<TResult> RunAsync(TState initialState, CancellationToken ct = default)
    {
        // 终止作用域存在时其令牌并入循环取消面（强制退出贯穿到底层 while）。
        var scopeToken = _scope?.Token ?? default;
        using var linked = scopeToken.CanBeCanceled && ct.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, scopeToken)
            : null;
        var token = linked?.Token ?? (scopeToken.CanBeCanceled ? scopeToken : ct);

        // 轮内某级 handler 收敛出的终态（TS/TO/TM）；None = 尚未收敛。
        var ended = LoopDecision.None;
        // E-12：终态携带的失败事实（阶段标识由 ActionPoint 给出），不再把超时压平成无原因的 Abort。
        Failure? endedFailure = null;

        // 复用最底层快照驱动循环引擎（TH-12）：execute=一轮内沿固定顺序推进各作用点；next=状态带回写。
        var engine = new SnapshotDrivenLoopEngine<TState, TState>();
        var snapshot = await engine.RunAsync(
            initialState: initialState,
            execute: async (s, token) =>
            {
                var state = s;
                foreach (var point in _points)
                {
                    var call = new ActionCall<TState>(state, point.StageId);
                    var (outcome, yield, failure) = await point.RunAsync(call, token).ConfigureAwait(false);
                    state = outcome.State;
                    // 固定顺序：某级收敛即不再推进后续级（终态短路口）。
                    if (yield is { } d && SpinalDecisions.IsTerminal(d))
                    {
                        ended = d;
                        endedFailure = failure;
                        break;
                    }
                }
                return state;
            },
            next: (_, roundState, _) => Task.FromResult(roundState),
            maxRounds: _maxRounds,
            ct: token,
            budgetTerminate: s =>
            {
                if (ended != LoopDecision.None)
                    return BudgetVerdict.FromDecision(ended, endedFailure);

                // E-13：作用域墙钟预算接线 —— scope 的 deadline 不会自己触发，必须在轮边界主动查。
                if (_scope is { HasDeadline: true } && _scope.Remaining <= TimeSpan.Zero)
                    return BudgetVerdict.TimedOut(
                        Failure.Environment(
                            FailureCodes.Timeout,
                            $"终止作用域墙钟预算耗尽（{_scope.Owner}）。"));

                return _budgetTerminate?.Invoke(s) ?? BudgetVerdict.Continue;
            }).ConfigureAwait(false);

        // 收敛：轮内终态优先；否则引擎唯一终态（Complete / 预算决策 TO·TM·Abort，禁默认继续）。
        var final = ended != LoopDecision.None
            ? ended
            : (snapshot.FinalVerdict == LoopVerdict.Complete ? LoopDecision.Complete : snapshot.FinalDecision);
        var failure = ended != LoopDecision.None ? endedFailure : snapshot.Failure;

        // E-13：终止作用域结算（此前只挂令牌不落终态，宿主无法区分「自然完成」与「失败/取消」）。
        if (_scope is not null)
        {
            var reason = snapshot.TerminatedByExternal
                ? TerminationReason.Cancelled
                : TerminationReasonMapping.FromLoopDecision(final);
            var outcome = TerminationReasonMapping.ToOutcome(reason, failure?.Message);
            if (outcome.IsSuccess)
                _scope.Complete();
            else if (!_scope.IsTerminated)
                _scope.Terminate(reason, failure?.ToString() ?? $"脊柱终态 {final}。");
        }

        return _converge(snapshot.FinalState, final, snapshot.Rounds.Count);
    }
}
