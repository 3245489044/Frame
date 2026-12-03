#nullable enable

using System;

namespace Modules.Frameworks.DeliveryChain;

/// <summary>交付链：终态转换（落屏 / 放弃 / 取代）。</summary>
public sealed partial class DeliveryChain
{
    /// <inheritdoc />
    public bool Apply(in DeliveryToken token, string cause)
    {
        RequireCause(cause);
        lock (_gate)
        {
            var entry = FindLocked(token.Id);
            if (entry.State != DeliveryState.Published)
            {
                return Refuse("delivery-apply-invalid:" + entry.State);
            }

            var counters = Of(entry.Subject);
            entry.State = DeliveryState.Applied;
            counters.PublishedLive--;
            counters.Applied++;
            counters.AppliedByCause[cause] =
                (counters.AppliedByCause.TryGetValue(cause, out var existing) ? existing : 0) + 1;
            return true;
        }
    }

    /// <inheritdoc />
    public bool Abandon(in DeliveryToken token, string cause)
    {
        RequireCause(cause);
        lock (_gate)
        {
            var entry = FindLocked(token.Id);
            if (!IsLive(entry.State))
            {
                return Refuse("delivery-abandon-invalid:" + entry.State);
            }

            var counters = Of(entry.Subject);
            LeaveLive(entry.State, counters);
            entry.State = DeliveryState.Abandoned;
            counters.Abandoned++;
            return true;
        }
    }

    /// <inheritdoc />
    public bool Supersede(in DeliveryToken token, string cause)
    {
        RequireCause(cause);
        lock (_gate)
        {
            var entry = FindLocked(token.Id);
            if (!IsLive(entry.State))
            {
                return Refuse("delivery-supersede-invalid:" + entry.State);
            }

            var counters = Of(entry.Subject);
            LeaveLive(entry.State, counters);
            entry.State = DeliveryState.Superseded;
            counters.Superseded++;
            return true;
        }
    }

    /// <inheritdoc />
    public int SupersedeOlder(string subject, long olderThanGeneration, string cause)
    {
        RequireCause(cause);
        if (olderThanGeneration <= 0) return 0;
        lock (_gate)
        {
            return SupersedeOlderLocked(subject, olderThanGeneration, Of(subject));
        }
    }

    /// <inheritdoc />
    public int AbandonLive(string subject, string cause)
    {
        RequireCause(cause);
        lock (_gate)
        {
            if (!_bySubject.TryGetValue(subject, out var list) || list.Count == 0) return 0;
            var counters = Of(subject);
            var abandoned = 0;
            foreach (var id in list)
            {
                var entry = _entries[id];
                if (!IsLive(entry.State)) continue;
                LeaveLive(entry.State, counters);
                entry.State = DeliveryState.Abandoned;
                counters.Abandoned++;
                abandoned++;
            }

            foreach (var id in list) _entries.Remove(id);
            list.Clear();
            return abandoned;
        }
    }
}
