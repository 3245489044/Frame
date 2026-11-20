namespace Share.Frameworks.Operations;

/// <summary>
/// 一次性租约：deadline / 身份 / 账本句柄都由 Host 发，子层不得自建。
/// <para>Provider 只允许经本对象推阶段/进度/跨进程证据；不允许自己 `CancelAfter`。</para>
/// <para>子层消费面 = <see cref="IOperationScope"/>（窄接口）；本类是实现，也是唯一能写账的句柄。</para>
/// </summary>
public sealed class OperationLease : IOperationScope, IAsyncDisposable
{
    private long _seq;
    private bool _disposed;

    internal OperationLease(
        string operationId,
        OperationKind kind,
        string scopeKey,
        OperationBudget budget,
        IOperationLedgerWriter ledger,
        OperationHeartbeat heartbeat)
    {
        OperationId = operationId;
        Kind = kind;
        ScopeKey = scopeKey;
        Budget = budget;
        Ledger = ledger;
        Heartbeat = heartbeat;
    }

    public string OperationId { get; }

    public OperationKind Kind { get; }

    public string ScopeKey { get; }

    /// <summary>唯一时钟（子层只拿 <see cref="Token"/>）。</summary>
    public OperationBudget Budget { get; }

    /// <summary>取消令牌（由预算派生）。</summary>
    public CancellationToken Token => Budget.Token;

    /// <summary>剩余预算（子层只读派生，不自建第二座钟）。</summary>
    public TimeSpan Remaining => Budget.Remaining;

    /// <summary>是否存在 deadline。</summary>
    public bool HasDeadline => Budget.HasDeadline;

    public IOperationLedgerWriter Ledger { get; }

    public IOperationHeartbeat Heartbeat { get; }

    /// <summary>推阶段：同时推进心跳与账本（阶段是可见化的最小单位）。</summary>
    public void ReportStage(string stage, string? detail = null)
    {
        ThrowIfDisposed();
        Heartbeat.Beat(stage, detail);
        Budget.Beat(stage);
        Write(OperationEventKinds.Stage, stage, detail);
    }

    /// <summary>推进度：只增（负增量被忽略），并推进心跳。</summary>
    public void ReportProgress(string key, long delta)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(key)) return;
        Heartbeat.AddProgress(key, delta);
        Heartbeat.Beat("progress", key);
        Budget.Beat(key);

        var counts = Heartbeat.Snapshot().Counts;
        Write(OperationEventKinds.Progress, key, detail: null, counts: counts);
    }

    /// <summary>跨进程证据（daemon 工具/脚本宿主/构建各阶段）；与本地日志分离。</summary>
    public void NoteExternal(string channel, string detail)
    {
        ThrowIfDisposed();
        Heartbeat.NoteExternal(channel, detail);
        Budget.Beat($"external:{channel}");
        Write(OperationEventKinds.Beat, $"external:{channel}", detail);
    }

    /// <summary>能力证据写入（Declared / Executable / Executed 三级）。</summary>
    public void ReportCapability(CapabilityReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ThrowIfDisposed();
        Write(OperationEventKinds.Capability, receipt.Name, receipt.Level.ToString());
    }

    /// <summary>
    /// 「已执行」回执：只有真实执行产物之后才允许调用。
    /// <para>为什么单列：<see cref="ReportCapability"/> 可写任意级，执行回执若也走它，
    /// 就无法在结构上区分「声明/可执行」与「确实执行过」（P5 的最小判别面）。</para>
    /// </summary>
    public void ReportExecuted(string capability)
    {
        if (string.IsNullOrWhiteSpace(capability))
            throw new ArgumentException("能力名不能为空。", nameof(capability));
        ThrowIfDisposed();
        Write(OperationEventKinds.Capability, capability, CapabilityLevel.Executed.ToString());
    }

    internal void Write(string evt, string? stage = null, string? detail = null, IReadOnlyDictionary<string, long>? counts = null)
    {
        var seq = Interlocked.Increment(ref _seq);
        Ledger.Write(new OperationEvent(
            OperationId,
            seq,
            DateTimeOffset.UtcNow,
            Kind.Id,
            evt,
            ScopeKey,
            stage,
            detail,
            counts));
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(OperationLease));
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        Budget.Dispose();
        return ValueTask.CompletedTask;
    }
}
