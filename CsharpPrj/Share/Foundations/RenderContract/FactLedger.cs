#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.RenderContract;

/// <summary>
/// 事实出口（L1）：事实离开产生方的**唯一写入形态**。
/// <para>产生方不得直接打日志或自建计数；一切事实经本接口进入 <see cref="FactLedger"/>，
/// 由账本统一携带 Key/Criterion/Baseline/Owner/Consumers。</para>
/// </summary>
public interface IFactSink
{
    /// <summary>写入一条事实。</summary>
    /// <param name="fact">不可变事实。</param>
    void Emit(RenderFact fact);
}

/// <summary>
/// 事实账本快照（L1）：**只读**。消费方只持有快照，不持账本、不回写、不 Dispose。
/// </summary>
public sealed class FactLedgerSnapshot
{
    internal FactLedgerSnapshot(IReadOnlyList<RenderFact> facts, long emitted, long sequence, int slotCount)
    {
        Facts = facts;
        Emitted = emitted;
        Sequence = sequence;
        SlotCount = slotCount;
    }

    /// <summary>按 (Key, Scope) 升序排列的当前槽事实。</summary>
    public IReadOnlyList<RenderFact> Facts { get; }

    /// <summary>累计写入次数（重写同槽也计数；只增）。</summary>
    public long Emitted { get; }

    /// <summary>最后一次写入的单调序号（0 = 尚未写入）。</summary>
    public long Sequence { get; }

    /// <summary>当前槽数（= <see cref="Facts"/> 数量）。</summary>
    public int SlotCount { get; }
}

/// <summary>
/// 事实账本（L1）：按 <c>(FactKey, FactScope)</c> **多槽**存储，并提供可注册的事实出口与只读快照。
/// <para>为什么多槽：单槽 last-write-wins 会让后发生的 scope 结论覆盖先发生的未收敛结论（08 的账本缺陷）。
/// 槽键含 scope 后，不同作用域的事实互不覆盖；同槽重写只表示「该作用域的最新观测」。</para>
/// <para>线程纪律：<see cref="Emit"/> 可从任意线程调用；账本内部写入与快照都在锁内完成，
/// 订阅者回调在锁外执行（避免重入死锁）。订阅者抛异常会向上传播（不静默吞掉出口故障）。</para>
/// </summary>
public sealed class FactLedger : IFactSink
{
    private readonly object _gate = new();
    private readonly Dictionary<SlotKey, RenderFact> _slots = new();
    private readonly List<IFactSink> _sinks = new();
    private long _emitted;
    private long _sequence;

    /// <summary>累计写入次数（只增；重写同槽也计数）。</summary>
    public long EmittedCount
    {
        get
        {
            lock (_gate) return _emitted;
        }
    }

    /// <summary>当前槽数。</summary>
    public int SlotCount
    {
        get
        {
            lock (_gate) return _slots.Count;
        }
    }

    /// <summary>最后写入的单调序号（0 = 尚未写入）。</summary>
    public long Sequence
    {
        get
        {
            lock (_gate) return _sequence;
        }
    }

    /// <summary>写入一条事实：先落本账，再按注册顺序转发给订阅出口。</summary>
    /// <param name="fact">不可变事实。</param>
    /// <exception cref="ArgumentNullException">事实为空。</exception>
    public void Emit(RenderFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);

        IFactSink[] sinks;
        lock (_gate)
        {
            _emitted++;
            _sequence++;
            _slots[new SlotKey(fact.Key, fact.Scope)] = fact;
            sinks = _sinks.Count == 0 ? Array.Empty<IFactSink>() : _sinks.ToArray();
        }

        foreach (var sink in sinks)
        {
            sink.Emit(fact);
        }
    }

    /// <summary>注册一个事实出口（只接收注册之后的事实；重复注册幂等）。</summary>
    /// <param name="sink">订阅出口。</param>
    /// <exception cref="ArgumentNullException">出口为空。</exception>
    public void Register(IFactSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (_gate)
        {
            if (!_sinks.Any(existing => ReferenceEquals(existing, sink)))
            {
                _sinks.Add(sink);
            }
        }
    }

    /// <summary>注销事实出口。</summary>
    /// <param name="sink">订阅出口。</param>
    /// <returns>是否确实移除了一个出口。</returns>
    public bool Unregister(IFactSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (_gate)
        {
            var index = _sinks.FindIndex(existing => ReferenceEquals(existing, sink));
            if (index < 0) return false;
            _sinks.RemoveAt(index);
            return true;
        }
    }

    /// <summary>读取某槽的最新事实。</summary>
    /// <param name="key">事实键。</param>
    /// <param name="scope">最细归因作用域。</param>
    /// <param name="fact">命中的事实；未命中为 <c>null</c>。</param>
    public bool TryGet(FactKey key, FactScope scope, out RenderFact? fact)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(scope);

        lock (_gate)
        {
            if (_slots.TryGetValue(new SlotKey(key, scope), out var found))
            {
                fact = found;
                return true;
            }

            fact = null;
            return false;
        }
    }

    /// <summary>
    /// 读取同一作用域下的一对事实（如 <c>layout.pending</c> / <c>layout.settled</c>）。
    /// <para>配对必须可追：两槽都存在才算配对成功，缺一侧即返回 <c>false</c>，
    /// 由调用方登记为「未追平」而不是把单侧当作对照。</para>
    /// </summary>
    /// <param name="firstKey">第一事实键（如 pending）。</param>
    /// <param name="secondKey">第二事实键（如 settled）。</param>
    /// <param name="scope">同一作用域。</param>
    /// <param name="first">第一事实；未命中为 <c>null</c>。</param>
    /// <param name="second">第二事实；未命中为 <c>null</c>。</param>
    public bool TryGetPair(
        FactKey firstKey,
        FactKey secondKey,
        FactScope scope,
        out RenderFact? first,
        out RenderFact? second)
    {
        ArgumentNullException.ThrowIfNull(firstKey);
        ArgumentNullException.ThrowIfNull(secondKey);
        ArgumentNullException.ThrowIfNull(scope);

        lock (_gate)
        {
            var hasFirst = _slots.TryGetValue(new SlotKey(firstKey, scope), out var foundFirst);
            var hasSecond = _slots.TryGetValue(new SlotKey(secondKey, scope), out var foundSecond);
            first = hasFirst ? foundFirst : null;
            second = hasSecond ? foundSecond : null;
            return hasFirst && hasSecond;
        }
    }

    /// <summary>取只读快照（事实按 Key、Scope 升序；累计计数在快照时刻冻结）。</summary>
    public FactLedgerSnapshot TakeSnapshot()
    {
        lock (_gate)
        {
            var facts = _slots.Values.ToArray();
            Array.Sort(facts, static (left, right) =>
            {
                var byKey = string.CompareOrdinal(left.Key.Value, right.Key.Value);
                return byKey != 0 ? byKey : string.CompareOrdinal(left.Scope.Value, right.Scope.Value);
            });

            return new FactLedgerSnapshot(Array.AsReadOnly(facts), _emitted, _sequence, _slots.Count);
        }
    }

    /// <summary>清空槽（累计计数与序号保持单调，便于发现「清空后又静默」）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _slots.Clear();
        }
    }

    private readonly record struct SlotKey(FactKey Key, FactScope Scope);
}
