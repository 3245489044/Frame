using System;

namespace Operation.LoopFoldMethod.Fold;

/// <summary>
/// 折叠预算（记账 + 执法）：坐标上限。折叠器逐点展开的边界，
/// 对「不可信外部算子」无限膨胀的强制执法层（预算耗尽 → <see cref="FoldCut.BudgetExhausted"/>）。
/// </summary>
public sealed record FoldBudget
{
    /// <summary>坐标上限（必须为正）。</summary>
    public int MaxCoordinate { get; }

    /// <summary>
    /// 构造折叠预算。<paramref name="maxCoordinate"/> 必须为正：
    /// 0 / 负数不是「无界」或「立即终止」的合法表达（旧实现会被 <c>Math.Max(1, …)</c> 静默抬成 1 轮）。
    /// 无界请显式使用 <see cref="Unlimited"/>，且只在带墙钟外部上限的宿主中使用。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCoordinate"/> 小于等于 0。</exception>
    public FoldBudget(int maxCoordinate)
    {
        if (maxCoordinate <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(maxCoordinate),
                maxCoordinate,
                "折叠预算必须为正：MaxCoordinate<=0 不是无界/立即终止的合法表达。无界请显式用 FoldBudget.Unlimited，并只在带墙钟外部上限的宿主中使用。");

        MaxCoordinate = maxCoordinate;
    }

    /// <summary>
    /// 无上限预算（仅由其他截断策略 / 取消终止）。它是 <see cref="int.MaxValue"/> 哨兵，
    /// 不可直接作为 <see cref="FoldEngine{TState,TVertex}"/> / <see cref="Signal.SignalDrivenFoldEngine{TState,TVertex}"/>
    /// 的运行预算（两者没有墙钟入口，入口即 fail-closed 拒绝）。
    /// </summary>
    public static FoldBudget Unlimited { get; } = new(int.MaxValue);

    /// <summary>是否为无界哨兵值（<see cref="int.MaxValue"/>）。</summary>
    public bool IsUnbounded => MaxCoordinate == int.MaxValue;

    /// <summary>是否已达坐标上限（预算耗尽）。坐标 = 已完成的展开步数。</summary>
    public bool Exhausted(int coordinate) => coordinate >= MaxCoordinate;

    /// <summary>
    /// 预算截断值的唯一判定点（D-02）：各截断策略不得各自重写「耗尽/继续」三元。
    /// </summary>
    public FoldCut Decide(int coordinate)
        => Exhausted(coordinate) ? FoldCut.BudgetExhausted : FoldCut.Continue;
}
