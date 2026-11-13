using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// 一轮调用的**作用域实现**（唯一写者 = 结算闸门 <see cref="RunCallSettlementGate"/>）。
/// <para>
/// 状态机（每个租约）：<c>InFlight → {Completed | Canceled | TimedOut | Failed | Abandoned}</c>；
/// 作用域状态：<c>Open → Sealed</c>（结算开始即封存，封存后新调用只能登记为抛弃）。
/// </para>
/// <para>
/// 结算顺序（**不可交换**）：① 取消 → ② 在飞事实可见 → ③ 排空 → ④ 抛弃归责 → ⑤ 发布结算快照。
/// 先 Release 容器再结算调用会产生「容器已结算 + 调用在飞」的不可见窗口，故本类只被闸门的
/// 不可分结算 API 调用（<see cref="RunCallSettlementGate.CommitAsync"/> / <see cref="RunCallSettlementGate.SettleAllAsync"/>）。
/// </para>
/// <para>
/// 谁写入：<see cref="Begin"/> 建租约（调用方报告终态）；<see cref="RegisterOrphan"/> 接管执行体；
/// <see cref="SettleAsync"/> 封存 + 排空 + 抛弃。
/// 谁清理：<see cref="SettleAsync"/> 释放全部租约令牌源并发布结算快照；闸门在容器结算后移除本作用域引用。
/// 进程退出：不持久化，注册面随进程消失（未结算的在飞调用由 <see cref="CallSettlementRegistry.HasOutstanding"/> 可见化）。
/// </para>
/// </summary>
internal sealed class CallScope : ICallScope
{
    private readonly CallSettlementRegistry _registry;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<long, CallLease> _leases = new();
    private readonly ConcurrentDictionary<long, CallLease> _refused = new();
    private readonly CancellationTokenRegistration _roundRegistration;
    private readonly int _lateFrameCapacity;

    private long _seq;
    private int _live;
    private int _maxLive;
    private int _orphans;
    private int _orphanMax;
    private int _sealed;
    private Task<CallSettlement>? _settlementTask;
    private CallSettlement? _settlement;

    public CallScope(
        string runId,
        int round,
        CancellationToken roundToken,
        DateTimeOffset? roundDeadlineUtc,
        CallSettlementRegistry registry,
        int lateFrameCapacity = 16)
    {
        RunId = runId;
        Round = round;
        RoundToken = roundToken;
        RoundDeadlineUtc = roundDeadlineUtc;
        _registry = registry;
        _lateFrameCapacity = lateFrameCapacity > 0 ? lateFrameCapacity : 16;
        if (roundToken.CanBeCanceled)
            _roundRegistration = roundToken.Register(static state => ((CallScope)state!).OnRoundTokenCanceled(), this);
    }

    public string RunId { get; }

    public int Round { get; }

    public CancellationToken RoundToken { get; }

    public DateTimeOffset? RoundDeadlineUtc { get; }

    public bool IsSealed => Volatile.Read(ref _sealed) != 0;

    public int OutstandingCount => Volatile.Read(ref _live);

    public bool HasOutstanding => Volatile.Read(ref _live) > 0;

    /// <summary>已接管、仍未收敛的执行体数。</summary>
    internal int OrphanCount => Volatile.Read(ref _orphans);

    /// <summary>本轮在飞峰值。</summary>
    internal int MaxOutstanding => Volatile.Read(ref _maxLive);

    public ICallLease Begin(CallDescriptor descriptor, CancellationToken callerToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var normalized = Normalize(descriptor);
        var id = Interlocked.Increment(ref _seq);

        if (IsSealed)
        {
            // 轮已结算 / 已封存：不得真实发起。登记为抛弃（可见、可查），并交出已取消令牌让执行体尽快收敛。
            var refused = new CallLease(this, normalized, CancellationToken.None, _lateFrameCapacity, refuseOnCreate: true);
            _refused[id] = refused;
            Publish();
            return refused;
        }

        var lease = new CallLease(this, normalized, callerToken, _lateFrameCapacity, refuseOnCreate: false);
        _leases[id] = lease;
        var live = Interlocked.Increment(ref _live);
        UpdateMax(ref _maxLive, live);
        Publish();
        return lease;
    }

    public void RegisterOrphan(Task body)
    {
        if (body is null) return;
        var live = Interlocked.Increment(ref _orphans);
        UpdateMax(ref _orphanMax, live);
        // 执行体收敛后自减（不等待、不抛；观察异常避免 UnobservedTaskException）。
        _ = body.ContinueWith(
            static (t, state) =>
            {
                _ = t.Exception;
                var scope = (CallScope)state!;
                Interlocked.Decrement(ref scope._orphans);
                scope.Publish();
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Publish();
    }

    public CallScopeSnapshot Snapshot()
    {
        var calls = new List<CallInFlight>(Math.Max(4, OutstandingCount));
        DateTimeOffset? lastProgress = null;
        foreach (var lease in _leases.Values)
        {
            var evidence = lease.Evidence;
            if (lastProgress is null || evidence.LastProgressAt > lastProgress) lastProgress = evidence.LastProgressAt;
            if (lease.IsOutstanding) calls.Add(lease.ToInFlight());
        }

        return new CallScopeSnapshot(
            RunId,
            Round,
            IsSealed,
            OutstandingCount,
            MaxOutstanding,
            OrphanCount,
            lastProgress,
            calls,
            Volatile.Read(ref _settlement));
    }

    public Task<CallSettlement> SettleAsync(CallSettlementOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_gate)
        {
            Interlocked.Exchange(ref _sealed, 1);
            _settlementTask ??= SettleCoreAsync(options, ct);
            return _settlementTask;
        }
    }

    /// <summary>租约终结回调（由 <see cref="CallLease"/> 在首次落终态时调用）。</summary>
    internal void OnLeaseTerminated()
    {
        if (Interlocked.Decrement(ref _live) < 0) Interlocked.Exchange(ref _live, 0);
        Publish();
    }

    /// <summary>发布当前事实（未结算轮 ⇒ live 槽；已结算 ⇒ 结算快照）。</summary>
    internal void Publish() => _registry.Publish(Snapshot());

    private CallDescriptor Normalize(CallDescriptor descriptor)
    {
        var callId = string.IsNullOrWhiteSpace(descriptor.CallId) ? Guid.NewGuid().ToString("N") : descriptor.CallId;
        var runId = string.IsNullOrWhiteSpace(descriptor.RunId) ? RunId : descriptor.RunId;
        var round = descriptor.Round > 0 ? descriptor.Round : Round;
        var deadline = descriptor.DeadlineUtc;
        if (RoundDeadlineUtc is { } roundDeadline && (deadline is null || roundDeadline < deadline))
            deadline = roundDeadline;
        return descriptor with { CallId = callId, RunId = runId, Round = round, DeadlineUtc = deadline };
    }

    private void OnRoundTokenCanceled()
    {
        // 轮令牌取消 = 轮超时或作用域取消：只置「已请求取消」，终态仍由执行体或结算排空落定。
        var reason = IsRoundDeadlineReached() ? CallCancelReason.RoundTimedOut : CallCancelReason.RunCanceled;
        foreach (var lease in _leases.Values)
            lease.RequestCancel(reason);
        Publish();
    }

    /// <summary>
    /// 归因判据：deadline **已到点**才算轮超时，不外扩提前量。
    /// 提前容差（曾经的 250ms）会把「用户在到点前主动停止」误记成轮超时（timeout 属 fatal 侧，
    /// 会误伤失败预算）；宁可在计时抖动下漏报超时（落在 RunCanceled），也不误报。
    /// </summary>
    private bool IsRoundDeadlineReached()
        => RoundDeadlineUtc is { } deadline && DateTimeOffset.UtcNow >= deadline;

    private async Task<CallSettlement> SettleCoreAsync(CallSettlementOptions options, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var outstanding = CollectOutstanding();
        var hadOutstanding = outstanding.Count > 0 || !_refused.IsEmpty;

        if (!hadOutstanding)
        {
            var empty = CallSettlement.Empty(RunId, Round, MaxOutstanding, OrphanCount);
            Volatile.Write(ref _settlement, empty);
            Publish();
            return empty;
        }

        // ① 取消：让执行体先有机会自行收敛（绝不「先 Release 再说」）。
        foreach (var lease in outstanding)
            lease.RequestCancel(options.CancelReason);

        // ② 在飞事实先可见（「轮已结算 + 调用在飞」在此窗口内可被查询）。
        Publish();

        // ③ 排空：限时等待执行体报告终态。
        if (outstanding.Count > 0)
            await DrainAsync(options.EffectiveGrace, ct).ConfigureAwait(false);

        // ④ 抛弃：已不可等待的调用必须被显式归责（不静默丢弃）。
        foreach (var lease in CollectOutstanding())
            lease.Abandon(options.KillOnAbandon);

        var settlement = BuildSettlement(options, watch.ElapsedMilliseconds);
        Volatile.Write(ref _settlement, settlement);

        DisposeLeases();
        _roundRegistration.Dispose();
        Publish();
        return settlement;
    }

    private async Task DrainAsync(TimeSpan grace, CancellationToken ct)
    {
        if (grace <= TimeSpan.Zero) return;
        var deadline = DateTimeOffset.UtcNow + grace;
        var delay = TimeSpan.FromMilliseconds(25);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (OutstandingCount == 0) return;
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (delay < TimeSpan.FromMilliseconds(100))
                delay += TimeSpan.FromMilliseconds(25);
        }
    }

    private List<CallLease> CollectOutstanding()
    {
        var list = new List<CallLease>();
        foreach (var lease in _leases.Values)
            if (lease.IsOutstanding)
                list.Add(lease);
        return list;
    }

    private CallSettlement BuildSettlement(CallSettlementOptions options, long elapsedMs)
    {
        var completed = new List<CallRecord>();
        var canceled = new List<CallRecord>();
        var timedOut = new List<CallRecord>();
        var failed = new List<CallRecord>();
        var abandoned = new List<CallRecord>();
        var late = new List<LateFrameSample>();
        var lateTotal = 0;

        foreach (var lease in _leases.Values)
        {
            var record = lease.ToRecord();
            switch (record.Outcome)
            {
                case CallOutcomeKind.Completed: completed.Add(record); break;
                case CallOutcomeKind.Canceled: canceled.Add(record); break;
                case CallOutcomeKind.TimedOut: timedOut.Add(record); break;
                case CallOutcomeKind.Abandoned: abandoned.Add(record); break;
                default: failed.Add(record); break;
            }

            lateTotal += lease.LateFrameTotal;
            CollectLate(lease, late, options.LateFrameCapacity);
        }

        foreach (var lease in _refused.Values)
        {
            abandoned.Add(lease.ToRecord());
            lateTotal += lease.LateFrameTotal;
            CollectLate(lease, late, options.LateFrameCapacity);
        }

        return new CallSettlement(
            RunId,
            Round,
            true,
            completed,
            canceled,
            timedOut,
            failed,
            abandoned,
            late,
            lateTotal,
            MaxOutstanding,
            OrphanCount,
            elapsedMs);
    }

    private void CollectLate(CallLease lease, List<LateFrameSample> sink, int capacity)
    {
        foreach (var sample in lease.LateSamples)
        {
            if (sink.Count >= capacity) return;
            sink.Add(sample);
        }
    }

    private void DisposeLeases()
    {
        foreach (var lease in _leases.Values) lease.Dispose();
        foreach (var lease in _refused.Values) lease.Dispose();
    }

    private static void UpdateMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current) return;
            current = seen;
        }
    }
}
