using System;
using System.Collections.Generic;
using Modules.Threading;

namespace Modules.Compute.Schedule;

/// <summary>
/// 按帧预算消费的 tile 批入口：在既有 <see cref="TileScheduler"/> 之上只加"本轮预算"这一层。
/// <para>不新增阶段/算子/计划类型：阶段图与代际语义仍由 <see cref="TileScheduler"/> 与
/// <see cref="TileStage"/> 提供；本类型只决定"本轮最多交付多少"。</para>
/// <para>预算耗尽即返回，剩余作业留在调度器内，下一轮继续（只延后不丢弃）。</para>
/// </summary>
public sealed class BudgetedComputeBatch : IDisposable
{
    private readonly TileScheduler _scheduler;
    private readonly bool _ownsScheduler;

    /// <summary>自建调度器（无窗口/无主线程派发时的直接执行语义）。</summary>
    public BudgetedComputeBatch(int maxConcurrency = 0)
        : this(new TileScheduler(maxConcurrency), ownsScheduler: true)
    {
    }

    /// <summary>复用外部调度器（与既有 worldgen 管线共享线程配额）。</summary>
    public BudgetedComputeBatch(TileScheduler scheduler)
        : this(scheduler, ownsScheduler: false)
    {
    }

    private BudgetedComputeBatch(TileScheduler scheduler, bool ownsScheduler)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _ownsScheduler = ownsScheduler;
    }

    public int PendingCount => _scheduler.PendingCount;

    public long CompletedJobs => _scheduler.CompletedJobs;

    public long FailedJobs => _scheduler.FailedJobs;

    /// <summary>登记一个 run；同 runKey 的旧版本立即作废（语义完全沿用 TileScheduler）。</summary>
    public void Schedule(long runKey, long version, IReadOnlyList<TileStage> stages)
        => _scheduler.Schedule(runKey, version, stages);

    /// <summary>
    /// 在毫秒与条数双上限内消费完成项；返回本轮实际交付数。
    /// <para>毫秒上限 ≤ 0 视为"本轮不再做新工作"（与 <see cref="WorkBudget.Begin"/> 同义）。</para>
    /// </summary>
    public int Pump(Action<JobOutcome> commit, int maxCommits, double maxMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(commit);
        if (maxCommits <= 0)
            return 0;

        var budget = WorkBudget.Begin(maxMilliseconds);
        int delivered = 0;
        while (delivered < maxCommits && !budget.Exhausted)
        {
            int step = _scheduler.Pump(1, commit);
            if (step <= 0)
                break;
            delivered += step;
        }

        return delivered;
    }

    public void Dispose()
    {
        if (_ownsScheduler)
            _scheduler.Dispose();
    }
}
