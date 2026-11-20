namespace Share.Frameworks.Operations;

/// <summary>
/// 心跳实现：阶段/最近心跳/只增计数/跨进程证据四件事，线程安全。
/// <para>只增计数（禁回退）；空转续命由调用方自律（对齐 TerminationScope.Beat 的「真实推进」语义）。</para>
/// </summary>
public sealed class OperationHeartbeat : IOperationHeartbeat
{
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);
    private string _stage;
    private string? _lastExternal;
    private DateTimeOffset _lastBeatAt;

    public OperationHeartbeat(OperationKind kind, string operationId, string scopeKey)
    {
        if (string.IsNullOrWhiteSpace(operationId)) throw new ArgumentException("操作标识不能为空。", nameof(operationId));
        Kind = kind;
        OperationId = operationId;
        ScopeKey = scopeKey ?? string.Empty;
        AcceptedAt = DateTimeOffset.UtcNow;
        _lastBeatAt = AcceptedAt;
        _stage = "accepted";
    }

    public OperationKind Kind { get; }

    public string OperationId { get; }

    public string ScopeKey { get; }

    public DateTimeOffset AcceptedAt { get; }

    /// <summary>最近心跳时刻（只读，供 Watchdog 扫描）。</summary>
    public DateTimeOffset LastBeatAt
    {
        get { lock (_gate) return _lastBeatAt; }
    }

    public void Beat(string stage, string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(stage)) return;
        lock (_gate)
        {
            _stage = detail is null ? stage : $"{stage}:{detail}";
            _lastBeatAt = DateTimeOffset.UtcNow;
        }
    }

    public void NoteExternal(string channel, string detail)
    {
        if (string.IsNullOrWhiteSpace(channel)) return;
        lock (_gate)
        {
            _lastExternal = string.IsNullOrWhiteSpace(detail) ? channel : $"{channel}:{detail}";
            _lastBeatAt = DateTimeOffset.UtcNow;
        }
    }

    public void AddProgress(string key, long delta)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate)
        {
            _counts.TryGetValue(key, out var current);
            _counts[key] = current + (delta < 0 ? 0 : delta); // 只增：负增量按 0 处理，禁回退
        }
    }

    public OperationSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new OperationSnapshot(
                OperationId,
                Kind,
                ScopeKey,
                _stage,
                AcceptedAt,
                _lastBeatAt,
                new Dictionary<string, long>(_counts, StringComparer.Ordinal),
                _lastExternal);
        }
    }
}
