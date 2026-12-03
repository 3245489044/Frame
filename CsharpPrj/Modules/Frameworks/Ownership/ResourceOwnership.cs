#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Frameworks.Ownership;

/// <summary>
/// 资源所有权实现（实例持有账本；零静态可变状态）。
/// <para>重入规则：同一持有者重复取同一资源的任何租约 ⇒ 嵌套租约（与既有上屏租约同语义）；
/// 不同持有者：写独占、读并发，写读互斥。</para>
/// </summary>
public sealed class ResourceOwnership : IResourceOwnership
{
    private sealed class Ledger
    {
        public string? Writer;
        public int WriterDepth;
        public readonly Dictionary<string, int> Readers = new(StringComparer.Ordinal);
    }

    private readonly object _gate = new();
    private readonly Dictionary<ResourceId, Ledger> _ledgers = new();
    private long _conflicts;

    /// <summary>写/读冲突累计次数（判据要求 0）。</summary>
    public long Conflicts => Interlocked.Read(ref _conflicts);

    /// <inheritdoc />
    public ResourceLease Acquire(ResourceId id, ResourceUse use, string holder)
    {
        RequireHolder(holder);
        lock (_gate)
        {
            if (TryAcquireLocked(id, use, holder, out var lease)) return lease!;
            Interlocked.Increment(ref _conflicts);
            throw new InvalidOperationException(
                "resource-lease-conflict:" + id + " use=" + use + " holder=" + holder);
        }
    }

    /// <inheritdoc />
    public bool TryClaimWriter(ResourceId id, string holder, out ResourceLease? lease)
    {
        RequireHolder(holder);
        lock (_gate)
        {
            return TryAcquireLocked(id, ResourceUse.Write, holder, out lease);
        }
    }

    /// <inheritdoc />
    public bool IsHeld(ResourceId id)
    {
        lock (_gate)
        {
            return _ledgers.TryGetValue(id, out var ledger) && ledger.Writer is not null;
        }
    }

    private bool TryAcquireLocked(ResourceId id, ResourceUse use, string holder, out ResourceLease? lease)
    {
        lease = null;
        if (!_ledgers.TryGetValue(id, out var ledger))
        {
            ledger = new Ledger();
            _ledgers[id] = ledger;
        }

        var write = use is ResourceUse.Write or ResourceUse.ReadWrite;
        if (ledger.Writer is not null)
        {
            if (!string.Equals(ledger.Writer, holder, StringComparison.Ordinal)) return false;
            ledger.WriterDepth++;
            lease = new ResourceLease(this, id, use, holder, nested: true);
            return true;
        }

        if (write)
        {
            foreach (var reader in ledger.Readers.Keys)
            {
                if (!string.Equals(reader, holder, StringComparison.Ordinal)) return false;
            }

            ledger.Readers.Clear();
            ledger.Writer = holder;
            ledger.WriterDepth = 1;
            lease = new ResourceLease(this, id, use, holder, nested: false);
            return true;
        }

        ledger.Readers[holder] = (ledger.Readers.TryGetValue(holder, out var depth) ? depth : 0) + 1;
        lease = new ResourceLease(this, id, use, holder, nested: ledger.Readers[holder] > 1);
        return true;
    }

    internal void Release(ResourceLease lease)
    {
        lock (_gate)
        {
            if (!_ledgers.TryGetValue(lease.Id, out var ledger)) return;
            if (lease.Use is ResourceUse.Write or ResourceUse.ReadWrite)
            {
                if (!string.Equals(ledger.Writer, lease.Holder, StringComparison.Ordinal)) return;
                ledger.WriterDepth--;
                if (ledger.WriterDepth <= 0)
                {
                    ledger.Writer = null;
                    ledger.WriterDepth = 0;
                }

                return;
            }

            if (ledger.Readers.TryGetValue(lease.Holder, out var depth))
            {
                if (depth <= 1) ledger.Readers.Remove(lease.Holder);
                else ledger.Readers[lease.Holder] = depth - 1;
            }
        }
    }

    private static void RequireHolder(string holder)
    {
        if (string.IsNullOrWhiteSpace(holder))
        {
            throw new ArgumentException("持有者标识不能为空", nameof(holder));
        }
    }
}
