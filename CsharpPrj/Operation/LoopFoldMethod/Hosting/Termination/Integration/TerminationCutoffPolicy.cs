using System;
using Modules.Threading;
using Operation.LoopFoldMethod.Cutoff;
using Operation.LoopFoldMethod.Fold;
using Share.TaskStatusPool.Loops;

namespace Operation.LoopFoldMethod.Termination;

/// <summary>
/// 折叠截断适配器 —— 把「终止作用域 + 终止预算」接到既有 <see cref="ICutoffPolicy{TState}"/>
/// （<see cref="FoldEngine{TState,TVertex}"/> 零改动接入）。
/// <para>裁决唯一权威是 <see cref="TerminationPolicy"/>（Share.TaskStatusPool.Loops）；本类不持有第二套策略链，
/// 也不自记账指纹/空转轮数（空转只可见化、不终止）。坐标去重由 FoldEngine 负责，本类不做重复缓存。</para>
/// </summary>
public sealed class TerminationCutoffPolicy<TState> : ICutoffPolicy<TState>
{
    private readonly TerminationScope _scope;
    private readonly ICutoffPolicy<TState>? _inner;
    private readonly Func<TState, Failure?>? _fatal;

    /// <param name="scope">终止作用域（墙钟预算来源）。</param>
    /// <param name="inner">内层截断策略（可为 null）。</param>
    /// <param name="fatal">结构事实：该折叠头是否已出现不可容忍失败；返回非 null 即熔断。
    /// 不提供 = 不声明失败熔断预算（不会把「未知」当成「否」）。</param>
    public TerminationCutoffPolicy(
        TerminationScope scope,
        ICutoffPolicy<TState>? inner = null,
        Func<TState, Failure?>? fatal = null)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _inner = inner;
        _fatal = fatal;
    }

    public FoldCut Decide(TState head, int coordinate, FoldBudget budget)
    {
        var failure = _fatal?.Invoke(head);
        var inputs = new TerminationInputs(
            Round: coordinate,
            MaxRounds: budget.MaxCoordinate,
            WallMs: (long)_scope.Elapsed.TotalMilliseconds,
            MaxWallMs: _scope.Budget.Total is { } total ? (long)total.TotalMilliseconds : 0,
            Halted: failure is not null);

        if (TerminationPolicy.ShouldTerminate(inputs, out var decision))
            return TerminationReasonMapping.ToFoldCut(TerminationReasonMapping.FromLoopDecision(decision));

        return _inner?.Decide(head, coordinate, budget) ?? FoldCut.Continue;
    }
}
