namespace Modules.Frameworks.ContextPlane;

/// <summary>
/// 分区登记器（C1 单写者）：同一 <see cref="ContextId"/> 只能登记一次；
/// 跨 owner 写必须经 Transfer（胶囊），本类不提供转移后的 owner 改写入口。
/// </summary>
public sealed class ContextPartitioner
{
    private readonly Dictionary<string, ContextPartitionEntry> _entries = new(StringComparer.Ordinal);

    public void Register(ContextId id, string owner)
    {
        if (string.IsNullOrWhiteSpace(owner))
        {
            throw new ArgumentException("context-owner-empty:" + id);
        }

        var key = id.ToString();
        if (_entries.TryGetValue(key, out var existing))
        {
            throw new InvalidOperationException($"context-owner-duplicate:{key} (owner={existing.Owner})");
        }

        _entries[key] = new ContextPartitionEntry(id, owner);
    }

    public string? OwnerOf(ContextId id)
        => _entries.TryGetValue(id.ToString(), out var entry) ? entry.Owner : null;

    public IReadOnlyList<ContextPartitionEntry> Entries
        => _entries.Values.OrderBy(e => e.Id.ToString(), StringComparer.Ordinal).ToArray();
}
