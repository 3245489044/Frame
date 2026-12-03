#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Frameworks.DeliveryChain;

/// <summary>
/// 交付链实现（实例持有账本；零静态可变状态）。
/// <para>令牌只能由 <see cref="Submit"/> 返回；状态转换只读账本内状态，不信任调用方持有的
/// 令牌快照（令牌的 <c>State</c> 字段仅作提示）。</para>
/// </summary>
public sealed partial class DeliveryChain : IDeliveryChain
{
    private sealed class Entry
    {
        public string Subject = string.Empty;
        public long Generation;
        public DeliveryState State;
    }

    private sealed class Counters
    {
        public long Submitted;
        public long Published;
        public long Applied;
        public long Superseded;
        public long Abandoned;
        public long Pending;
        public long PublishedLive;
        public readonly Dictionary<string, long> AppliedByCause = new(StringComparer.Ordinal);
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = new();
    private readonly Dictionary<string, List<Guid>> _bySubject = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Counters> _counters = new(StringComparer.Ordinal);
    private long _refusals;

    /// <inheritdoc />
    public long Refusals => Interlocked.Read(ref _refusals);

    /// <summary>最近一次被拒的受控原因（诊断用；不参与判据）。</summary>
    public string? LastRefusal { get; private set; }

    /// <inheritdoc />
    public DeliveryToken Submit(string subject, long generation)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("交付主体不能为空", nameof(subject));
        }

        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation), generation, "交付代次必须 > 0");
        }

        lock (_gate)
        {
            var counters = Of(subject);
            // 新代次隐含取代更早的在途令牌：交付账的「被取代」不靠第二个写者记账。
            SupersedeOlderLocked(subject, generation, counters);

            var id = Guid.NewGuid();
            _entries[id] = new Entry { Subject = subject, Generation = generation, State = DeliveryState.Submitted };
            if (!_bySubject.TryGetValue(subject, out var list))
            {
                list = new List<Guid>(4);
                _bySubject[subject] = list;
            }

            list.Add(id);
            counters.Submitted++;
            counters.Pending++;
            return new DeliveryToken(id, subject, generation, DeliveryState.Submitted);
        }
    }

    /// <inheritdoc />
    public bool Publish(in DeliveryToken token)
    {
        lock (_gate)
        {
            var entry = FindLocked(token.Id);
            if (entry.State != DeliveryState.Submitted)
            {
                return Refuse("delivery-publish-invalid:" + entry.State);
            }

            var counters = Of(entry.Subject);
            entry.State = DeliveryState.Published;
            counters.Pending--;
            counters.PublishedLive++;
            counters.Published++;
            return true;
        }
    }
}
