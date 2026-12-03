#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Frameworks.DeliveryChain;

/// <summary>交付链：快照与私有账本操作。</summary>
public sealed partial class DeliveryChain
{
    /// <inheritdoc />
    public DeliveryCounts Snapshot(string subject)
    {
        lock (_gate)
        {
            if (!_counters.TryGetValue(subject, out var counters)) return DeliveryCounts.Empty;
            return new DeliveryCounts(
                counters.Submitted, counters.Published, counters.Applied, counters.Superseded,
                counters.Abandoned, counters.Pending, counters.PublishedLive,
                new Dictionary<string, long>(counters.AppliedByCause, StringComparer.Ordinal));
        }
    }

    /// <inheritdoc />
    public DeliveryCounts SnapshotAll()
    {
        lock (_gate)
        {
            long submitted = 0, published = 0, applied = 0, superseded = 0, abandoned = 0, pending = 0, live = 0;
            var causes = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var counters in _counters.Values)
            {
                submitted += counters.Submitted;
                published += counters.Published;
                applied += counters.Applied;
                superseded += counters.Superseded;
                abandoned += counters.Abandoned;
                pending += counters.Pending;
                live += counters.PublishedLive;
                foreach (var pair in counters.AppliedByCause)
                {
                    causes[pair.Key] = (causes.TryGetValue(pair.Key, out var existing) ? existing : 0) + pair.Value;
                }
            }

            return new DeliveryCounts(submitted, published, applied, superseded, abandoned, pending, live, causes);
        }
    }

    private Counters Of(string subject)
    {
        if (!_counters.TryGetValue(subject, out var counters))
        {
            counters = new Counters();
            _counters[subject] = counters;
        }

        return counters;
    }

    private Entry FindLocked(Guid id)
    {
        if (!_entries.TryGetValue(id, out var entry))
        {
            throw new InvalidOperationException("delivery-token-unknown:" + id);
        }

        return entry;
    }

    // 取代更早的在途令牌；顺带清掉终态条目（账本只保留在途集合，累计量在 Counters）。
    private int SupersedeOlderLocked(string subject, long generation, Counters counters)
    {
        if (!_bySubject.TryGetValue(subject, out var list) || list.Count == 0) return 0;
        var superseded = 0;
        var keep = new List<Guid>(list.Count);
        foreach (var id in list)
        {
            var entry = _entries[id];
            if (!IsLive(entry.State))
            {
                _entries.Remove(id);
                continue;
            }

            if (entry.Generation < generation)
            {
                LeaveLive(entry.State, counters);
                entry.State = DeliveryState.Superseded;
                counters.Superseded++;
                superseded++;
                _entries.Remove(id);
                continue;
            }

            keep.Add(id);
        }

        list.Clear();
        list.AddRange(keep);
        return superseded;
    }

    private static bool IsLive(DeliveryState state)
        => state is DeliveryState.Submitted or DeliveryState.Published;

    private static void LeaveLive(DeliveryState state, Counters counters)
    {
        if (state == DeliveryState.Submitted) counters.Pending--;
        else if (state == DeliveryState.Published) counters.PublishedLive--;
    }

    private static void RequireCause(string cause)
    {
        if (string.IsNullOrWhiteSpace(cause))
        {
            throw new ArgumentException("原因码不能为空", nameof(cause));
        }
    }

    private bool Refuse(string text)
    {
        Interlocked.Increment(ref _refusals);
        LastRefusal = text;
        return false;
    }
}
