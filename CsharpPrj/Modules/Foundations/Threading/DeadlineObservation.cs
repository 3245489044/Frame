namespace Modules.Threading;

/// <summary>
/// 预算判据的三态出口。<see cref="Inactive"/> = 预算关闭（0/负），判据恒不越界。
/// <para>取消不是第四态：取消由 <see cref="DeadlineScope.Canceled"/> 独立标志承载，
/// 否则「关窗」会污染「超预算」的分子。</para>
/// </summary>
public enum DeadlineDisposition
{
    /// <summary>预算未启用。</summary>
    Inactive = 0,

    /// <summary>工作时间未越过预算。</summary>
    WithinBudget = 1,

    /// <summary>工作时间越过预算。</summary>
    OverBudget = 2,
}

/// <summary>
/// 一次越界观测（结构事实，不含执行者叙述）。
/// <para><see cref="WorkMs"/> 是判据实际比较的量（= <see cref="WallMs"/> − <see cref="CompensatedMs"/>）；
/// <see cref="OverrunMs"/> = WorkMs − BudgetMs（&gt; 0 才发观测）。取消导致的结束不发观测，
/// 因此本记录无「取消」维度 —— 取消由调用方的 <c>canceled:&lt;相位&gt;</c> 归因单独承载。</para>
/// </summary>
public readonly record struct DeadlineObservation(
    string Phase,
    int BudgetMs,
    double WallMs,
    double WorkMs,
    double OverrunMs,
    double CompensatedMs,
    int ThreadId,
    long AtUtcTicks);
