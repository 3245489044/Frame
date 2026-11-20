using System.Collections.Concurrent;
using Modules.Threading;

namespace Share.Frameworks.Operations;

/// <summary>
/// 长操作唯一装配面（L3）：生成租约 → 选 Provider → 执行 → 产终态 → 全程推事件。
/// <para>硬约束：Host 内<b>禁止</b> <c>switch (Kind)</c>；领域知识只在 Provider；Host 只查表 + 记账 + 裁决。</para>
/// <para>契约：Detach（<see cref="SubmitAsync"/>）只返 <see cref="AcceptedReceipt"/>；
/// 同步路径（<see cref="SubmitAndWaitAsync"/>）只返 <see cref="CompletedOutcome"/>。</para>
/// </summary>
public sealed partial class OperationHost : IAsyncDisposable
{
    private readonly ProviderRegistry _registry;
    private readonly OperationProfileSet _profiles;
    private readonly OperationsOptions _options;
    private readonly IOperationLedgerWriter _ledger;
    private readonly OperationWatchdog? _watchdog;
    private readonly ConcurrentDictionary<string, Task> _inflight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OperationState> _leases = new(StringComparer.Ordinal);
    private bool _disposed;

    public OperationHost(
        ProviderRegistry registry,
        OperationProfileSet profiles,
        OperationsOptions options,
        IOperationLedgerWriter? ledger = null,
        OperationWatchdog? watchdog = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _ledger = ledger ?? new JsonlOperationLedgerWriter(options.ResolveLedgerDirectory(), options.ResolveBatch());
        _watchdog = watchdog;
    }

    /// <summary>是否接管（Off ⇒ 提交入口拒绝；调用方必须显式判断，禁静默回退旧路径）。</summary>
    public bool Enabled => _options.Enabled;

    public OperationsOptions Options => _options;

    public OperationWatchdog? Watchdog => _watchdog;

    /// <summary>最近一次停滞扫描异常（null = 无；供宿主可见化，禁静默吞）。</summary>
    public string? LastScanError { get; private set; }

    /// <summary>最近一次停机排空是否超时（true ⇒ 仍有在飞操作，账本已可见化）。</summary>
    public bool LastDrainTimedOut { get; private set; }

    /// <summary>
    /// 提交并立即返回「已受理」（Detach）。后台执行；异常不反向上抛（落 <c>abandoned</c>）。
    /// </summary>
    public Task<AcceptedReceipt> SubmitAsync(OperationDescriptor descriptor, CancellationToken ct = default)
    {
        var state = Prepare(descriptor, ct);
        state.Lease.Write(OperationEventKinds.Accepted, stage: "accepted");
        WriteBudget(state.Lease);

        var task = Task.Run(() => RunGuardedAsync(state));
        _inflight[state.OperationId] = task;

        return Task.FromResult(new AcceptedReceipt(state.OperationId));
    }

    /// <summary>
    /// 提交并等待「完成」（同步路径）。返回类型固定 <see cref="CompletedOutcome"/>，不存在「已受理」的同义返回。
    /// </summary>
    public async Task<CompletedOutcome> SubmitAndWaitAsync(OperationDescriptor descriptor, CancellationToken ct = default)
    {
        var state = Prepare(descriptor, ct);
        state.Lease.Write(OperationEventKinds.Accepted, stage: "accepted");
        WriteBudget(state.Lease);

        try
        {
            return await RunGuardedAsync(state).ConfigureAwait(false);
        }
        finally
        {
            _inflight.TryRemove(state.OperationId, out _);
        }
    }

    /// <summary>
    /// 扫描停滞（委托 <see cref="OperationWatchdog"/>）并**在此唯一落账**：Stalled 事件 + 升级裁决。
    /// <para>为什么写在这里：Watchdog 只读心跳、不持账本；若宿主各自写，会变成第二个账本入口。</para>
    /// <para>升级仅在 <see cref="OperationsStallMode.Enforce"/> 生效，且终止仍经预算（不新建取消源）。</para>
    /// </summary>
    public IReadOnlyList<OperationStall> ScanStalls(DateTimeOffset? now = null)
    {
        var stalls = _watchdog?.Scan(now) ?? Array.Empty<OperationStall>();
        if (stalls.Count == 0) return stalls;

        var recorded = new List<OperationStall>(stalls.Count);
        foreach (var stall in stalls)
        {
            if (!_leases.TryGetValue(stall.OperationId, out var state)) continue;

            try
            {
                var detail = $"stage={stall.Stage};silentMs={(long)stall.Silent.TotalMilliseconds};"
                    + $"escalations={stall.Escalations};escalated={(stall.Escalated ? "true" : "false")}";
                state.Lease.Write(OperationEventKinds.Stalled, stall.Stage, detail);

                if (stall.Escalated && _options.Stall == OperationsStallMode.Enforce)
                {
                    state.Lease.Budget.Terminate(TerminationReason.IdleHung, "watchdog-escalated");
                }

                recorded.Add(stall);
            }
            catch (Exception ex)
            {
                // 可见化而非吞掉：异常进 LastScanError，宿主负责落日志（AX.NoSilentOutlet D 档）。
                LastScanError = $"{ex.GetType().Name}:{ex.Message}";
            }
        }

        return recorded;
    }

    /// <summary>等待全部在飞操作收敛；不在飞 ⇒ 立即返回。</summary>
    public Task DrainAsync() => DrainAsync(null);

    /// <summary>等待全部在飞操作收敛（停机/测试用）；给出超时即**有界**返回。</summary>
    public async Task DrainAsync(TimeSpan? timeout)
    {
        var tasks = _inflight.Values.ToArray();
        if (tasks.Length == 0) return;

        var all = Task.WhenAll(tasks);
        if (timeout is not { } limit)
        {
            await all.ConfigureAwait(false);
            return;
        }

        var completed = await Task.WhenAny(all, Task.Delay(limit)).ConfigureAwait(false);
        if (!ReferenceEquals(completed, all))
        {
            LastDrainTimedOut = true;
            return;
        }

        await all.ConfigureAwait(false);
    }

    /// <summary>预算根事件（一次操作恰一条；四问闭合的第一问）。</summary>
    private static void WriteBudget(OperationLease lease)
    {
        var trace = lease.Budget.Snapshot();
        var remaining = trace.HasDeadline ? ((long)trace.Remaining.TotalMilliseconds).ToString() : "-1";
        var detail = $"declaredMs={(long)trace.DeclaredTotal.TotalMilliseconds};remainingMs={remaining};"
            + $"children={trace.ChildCount};expired={(trace.Expired ? "true" : "false")};origin={trace.Origin}";
        lease.Write(OperationEventKinds.Budget, stage: "budget", detail: detail);
    }

    private OperationState Prepare(OperationDescriptor descriptor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ThrowIfDisposed();

        if (!_options.Enabled)
            throw new InvalidOperationException("Operations.Mode=off：Host 未接管（须显式声明 shadow/enforce 后才可提交）。");

        var profile = _profiles.Required(descriptor.Kind);       // 未知 kind ⇒ 抛（声明面完整性）
        var provider = _registry.Required(descriptor.Kind);      // 未注册 Provider ⇒ 抛
        var operationId = $"{descriptor.Kind.Id}-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}";

        var budget = OperationBudget.Root(
            operationId,
            new TerminationBudget(
                Total: profile.Deadline,
                Idle: profile.Stall.IsEnabled ? profile.Stall.SilentLimit : null),
            origin: $"operation/{descriptor.Kind.Id}");

        var heartbeat = new OperationHeartbeat(descriptor.Kind, operationId, descriptor.ScopeKey);
        var lease = new OperationLease(operationId, descriptor.Kind, descriptor.ScopeKey, budget, _ledger, heartbeat);

        _watchdog?.Track(operationId, profile.Stall, heartbeat);

        // 外部取消只「登记到预算」，不新建第二个令牌源（I-1：一时钟）。
        var cancellation = default(CancellationTokenRegistration);
        if (ct.CanBeCanceled)
        {
            cancellation = ct.Register(static state =>
            {
                var (b, reason) = ((OperationBudget Budget, TerminationReason Reason))state!;
                b.Terminate(reason, "caller-cancelled");
            }, (budget, TerminationReason.Cancelled));
        }

        var state = new OperationState(operationId, descriptor, profile, provider, budget, heartbeat, lease, cancellation);
        _leases[operationId] = state;
        return state;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(OperationHost));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        // 有界排空（对齐 SHUTDOWN_CONVERGENCE_MS=20000）：超时不清账、不静默丢弃，只置可见标志。
        await DrainAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
    }

    private sealed record OperationState(
        string OperationId,
        OperationDescriptor Descriptor,
        OperationProfile Profile,
        IOperationProvider Provider,
        OperationBudget Budget,
        OperationHeartbeat Heartbeat,
        OperationLease Lease,
        CancellationTokenRegistration Cancellation);

}
