using System.Collections.Concurrent;

namespace Share.Frameworks.Operations;

/// <summary>一次停滞判定（report 语义，非终止）：安静超过阈值，且给出升级次数。</summary>
public sealed record OperationStall(
    string OperationId,
    OperationKind Kind,
    string Stage,
    TimeSpan Silent,
    int Escalations,
    bool Escalated);

/// <summary>
/// 停滞看门狗：单例扫「最近心跳」，超阈发 <see cref="OperationStall"/>。
/// <para>只认心跳（<see cref="IOperationHeartbeat"/>），不认日志；连续 <c>EscalateAfter</c> 次超阈升级为可裁决失败。
/// 本类不持有取消权（终止仍由 <see cref="OperationBudget"/> 唯一裁决），避免第二个终止点。</para>
/// </summary>
public sealed class OperationWatchdog
{
    private sealed class Entry
    {
        public required IOperationHeartbeat Heartbeat { get; init; }
        public required StallPolicy Policy { get; init; }
        public int Escalations;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    /// <summary>登记（同一 operationId 二次登记即抛：单写者）。</summary>
    public void Track(string operationId, StallPolicy policy, IOperationHeartbeat heartbeat)
    {
        if (string.IsNullOrWhiteSpace(operationId)) throw new ArgumentException("操作标识不能为空。", nameof(operationId));
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(heartbeat);

        var entry = new Entry { Heartbeat = heartbeat, Policy = policy };
        if (!_entries.TryAdd(operationId, entry))
            throw new InvalidOperationException($"操作 {operationId} 已登记看门狗（单写者）。");
    }

    public void Untrack(string operationId)
    {
        if (!string.IsNullOrWhiteSpace(operationId)) _entries.TryRemove(operationId, out _);
    }

    /// <summary>
    /// 扫描一次：返回本次超阈的操作（未启用停滞判据的策略跳过）。
    /// <para>连续超阈（每轮扫描 +1）达到 <c>EscalateAfter</c> ⇒ <see cref="OperationStall.Escalated"/> = true。</para>
    /// </summary>
    public IReadOnlyList<OperationStall> Scan(DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var stalls = new List<OperationStall>();

        foreach (var pair in _entries)
        {
            var entry = pair.Value;
            if (!entry.Policy.IsEnabled) continue;

            var snapshot = entry.Heartbeat.Snapshot();
            var silent = at - snapshot.LastBeatAt;
            if (silent <= entry.Policy.SilentLimit)
            {
                // 心跳恢复 ⇒ 连续计数清零（否则偶发一次静默会永久累积成「升级」）。
                if (entry.Escalations != 0) Interlocked.Exchange(ref entry.Escalations, 0);
                continue;
            }

            var escalations = Interlocked.Increment(ref entry.Escalations);
            var escalated = entry.Policy.EscalateAfter > 0 && escalations >= entry.Policy.EscalateAfter;

            stalls.Add(new OperationStall(
                pair.Key,
                snapshot.Kind,
                snapshot.Stage,
                silent,
                escalations,
                escalated));
        }

        return stalls
            .OrderBy(s => s.OperationId, StringComparer.Ordinal)
            .ToArray();
    }
}
