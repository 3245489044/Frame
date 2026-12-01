using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Governance;

/// <summary>一次预算预留的结算凭据：<see cref="Commit"/> 记真实用量，<see cref="Abort"/> 释放预留。</summary>
public sealed class BudgetReservation : IDisposable
{
    private readonly ILimitLease? _lease;
    private readonly Action<long?>? _commit;
    private readonly Action? _abort;
    private bool _done;

    internal BudgetReservation(
        BudgetDimension dimension,
        long amount,
        bool granted,
        string? reason = null,
        ILimitLease? lease = null,
        Action<long?>? commit = null,
        Action? abort = null)
    {
        Dimension = dimension;
        Amount = amount;
        Granted = granted;
        Reason = reason;
        _lease = lease;
        _commit = commit;
        _abort = abort;
    }

    public BudgetDimension Dimension { get; }

    /// <summary>预留量（时间维度 = 毫秒）。</summary>
    public long Amount { get; }

    public bool Granted { get; }

    /// <summary>拒绝原因（受控词/领域原因；仅 <see cref="Granted"/> = false 时有值）。</summary>
    public string? Reason { get; }

    /// <summary>提交真实用量；<c>null</c> = Unknown（不写 0）。</summary>
    public void Commit(long? actualUsage = null)
    {
        if (_done) return;
        _done = true;
        _lease?.Commit(actualUsage);
        _commit?.Invoke(actualUsage);
    }

    /// <summary>释放预留但不变更已用（失败/取消路径）。</summary>
    public void Abort()
    {
        if (_done) return;
        _done = true;
        _lease?.Abort();
        _abort?.Invoke();
    }

    /// <summary>未显式结算即释放预留（等价 Abort）。</summary>
    public void Dispose() => Abort();
}

/// <summary>某维度预算快照：额度 / 已用 / 在飞预留。</summary>
public readonly record struct BudgetRemaining(
    BudgetDimension Dimension,
    long? Limit,
    long Used,
    long Reserved)
{
    /// <summary>剩余可用；额度不限时为 <c>null</c>（不把「不限」误算成 0）。</summary>
    public long? Available => Limit is { } limit ? Math.Max(0, limit - Used - Reserved) : null;
}

/// <summary>
/// 预算治理端口（唯一结算口径）：Reserve 两相预留 → Commit 真实用量 / Abort 释放；
/// Remaining 读剩余；Deadline 读边界绝对截止。
/// <para>时间口径由本端口统一；调用/令牌/节点由 <see cref="ILimitKernel"/> 记账（有内核时），
/// 无内核时退化为本实例本地计量（仅用于单进程/单测）。</para>
/// </summary>
public interface IBudgetGovernor
{
    /// <summary>计划期派生的预算计划（运行期只读）。</summary>
    BudgetPlan Plan { get; }

    /// <summary>两相预留；返回的 <see cref="BudgetReservation"/> 必须 Commit 或 Abort。</summary>
    BudgetReservation Reserve(BudgetDimension dimension, long amount, string? scopeId = null);

    /// <summary>结算预留（真实用量为空 = Unknown）。</summary>
    void Commit(BudgetReservation reservation, long? actualUsage = null);

    /// <summary>读取某维度剩余额度。</summary>
    BudgetRemaining Remaining(BudgetDimension dimension, string? scopeId = null);

    /// <summary>读取某边界的绝对截止（相对时间按 governor 起点换算；与计划绝对截止取较早者）。</summary>
    DateTimeOffset? Deadline(BudgetBoundary boundary);
}

/// <summary>
/// 预算治理默认实现：计划期 <see cref="BudgetPlan"/> 一次派生，运行期只做预留/结算/读剩余。
/// <para>不新建第二套时钟：时间维度以 <see cref="TimeProvider"/> 取起点差值；调用/令牌/节点委托
/// <see cref="ILimitKernel"/>（同一 scope+resource 只由内核计量）。</para>
/// </summary>
public sealed class BudgetGovernor : IBudgetGovernor
{
    private readonly object _gate = new();
    private readonly Dictionary<BudgetDimension, LocalCounter> _local = new();
    private readonly ILimitKernel? _kernel;
    private readonly TimeProvider _clock;
    private readonly DateTimeOffset _startedAt;
    private readonly string? _scopeId;

    public BudgetGovernor(
        BudgetPlan plan,
        ILimitKernel? kernel = null,
        TimeProvider? clock = null,
        string? scopeId = null)
    {
        Plan = (plan ?? throw new ArgumentNullException(nameof(plan))).Validate();
        _kernel = kernel;
        _clock = clock ?? TimeProvider.System;
        _startedAt = _clock.GetUtcNow();
        _scopeId = string.IsNullOrWhiteSpace(scopeId) ? null : scopeId;
    }

    public BudgetPlan Plan { get; }

    public BudgetReservation Reserve(BudgetDimension dimension, long amount, string? scopeId = null)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount), amount, "预留量不能为负。");

        var limit = Plan.Total.For(dimension);

        if (dimension == BudgetDimension.Time)
            return ReserveLocal(dimension, amount, limit);

        if (_kernel is not null)
        {
            var lease = _kernel.Begin(ResourceFor(dimension), amount, scopeId ?? _scopeId);
            if (!lease.Decision.IsAllowed)
            {
                var reason = lease.Decision.Reason;
                lease.Dispose();
                return new BudgetReservation(dimension, amount, granted: false, reason);
            }

            return new BudgetReservation(dimension, amount, granted: true, lease: lease);
        }

        return ReserveLocal(dimension, amount, limit);
    }

    public void Commit(BudgetReservation reservation, long? actualUsage = null)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        reservation.Commit(actualUsage);
    }

    public BudgetRemaining Remaining(BudgetDimension dimension, string? scopeId = null)
    {
        var limit = Plan.Total.For(dimension);

        if (dimension == BudgetDimension.Time)
        {
            lock (_gate)
                return new BudgetRemaining(dimension, limit, ElapsedMsLocked(), ReservedLocked(dimension));
        }

        if (_kernel is not null)
        {
            try
            {
                var snapshot = _kernel.Snapshot(scopeId ?? _scopeId ?? "process");
                var resource = ResourceFor(dimension);
                foreach (var item in snapshot.Resources)
                {
                    if (string.Equals(item.Resource, resource, StringComparison.Ordinal))
                        return new BudgetRemaining(dimension, limit ?? item.Limit, item.Used, item.Reserved);
                }

                return new BudgetRemaining(dimension, limit, 0, 0);
            }
            catch (InvalidOperationException)
            {
                // 作用域已释放/未进入：退回本地视图，不伪造内核数据。
            }
        }

        lock (_gate)
        {
            var counter = LocalLocked(dimension);
            return new BudgetRemaining(dimension, limit, counter.Used, counter.Reserved);
        }
    }

    public DateTimeOffset? Deadline(BudgetBoundary boundary)
    {
        var time = Plan.LimitsFor(boundary).Time;
        DateTimeOffset? relative = time is { } span && span > TimeSpan.Zero && span != Timeout.InfiniteTimeSpan
            ? _startedAt + span
            : null;

        var absolute = Plan.DeadlineUtc;
        if (relative is null) return absolute;
        if (absolute is null) return relative;
        return relative.Value <= absolute.Value ? relative : absolute;
    }

    private BudgetReservation ReserveLocal(BudgetDimension dimension, long amount, long? limit)
    {
        lock (_gate)
        {
            var counter = LocalLocked(dimension);
            var used = dimension == BudgetDimension.Time ? ElapsedMsLocked() : counter.Used;
            if (limit is { } cap && used + counter.Reserved + amount > cap)
            {
                var remaining = Math.Max(0, cap - used - counter.Reserved);
                return new BudgetReservation(
                    dimension, amount, granted: false,
                    $"预算不足（{dimension} 剩余 {remaining}，需 {amount}）");
            }

            counter.Reserved += amount;
            return new BudgetReservation(
                dimension, amount, granted: true,
                commit: actual =>
                {
                    lock (_gate)
                    {
                        var c = LocalLocked(dimension);
                        c.Reserved = Math.Max(0, c.Reserved - amount);
                        // 时间维度已按起点差值计量，提交不再二次累加；其余维度提交真实用量。
                        if (dimension != BudgetDimension.Time) c.Used += actual ?? amount;
                    }
                },
                abort: () =>
                {
                    lock (_gate)
                    {
                        var c = LocalLocked(dimension);
                        c.Reserved = Math.Max(0, c.Reserved - amount);
                    }
                });
        }
    }

    private long ElapsedMsLocked()
        => (long)Math.Max(0, (_clock.GetUtcNow() - _startedAt).TotalMilliseconds);

    private long ReservedLocked(BudgetDimension dimension) => LocalLocked(dimension).Reserved;

    private LocalCounter LocalLocked(BudgetDimension dimension)
    {
        if (!_local.TryGetValue(dimension, out var counter))
        {
            counter = new LocalCounter();
            _local[dimension] = counter;
        }

        return counter;
    }

    private static string ResourceFor(BudgetDimension dimension) => dimension switch
    {
        BudgetDimension.Calls => ResourceKeys.LlmCalls,
        BudgetDimension.Tokens => ResourceKeys.LlmTokens,
        BudgetDimension.Nodes => ResourceKeys.AgentNodes,
        BudgetDimension.Time => ResourceKeys.WallMs,
        _ => throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "未知预算维度。"),
    };

    private sealed class LocalCounter
    {
        public long Used;
        public long Reserved;
    }
}
