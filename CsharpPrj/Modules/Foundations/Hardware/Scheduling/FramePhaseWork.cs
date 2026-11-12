using System.Collections.Generic;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 相位执行额度：帧泵在调用相位体前把<b>当前剩余额度</b>交给它，相位体据此决定本拍做多少、余下留到下一帧。
/// <para><see langword="null"/> = 该维度不设上限；非 null 时是已经扣掉本拍已用量的剩余值。</para>
/// <para>相位体只读本对象，不得缓存（每相位每次调用一份，复用实例）。</para>
/// </summary>
public readonly record struct FramePhaseBudget(
    FramePhase Phase,
    int? ItemsAllowed,
    double? MillisecondsRemaining);

/// <summary>
/// 相位体的通道记账本：相位体把本拍实际消费的条目记到具体通道上，由帧泵在相位结束后统一入账。
/// <para>实例由帧泵持有并复用；相位体<b>不得跨调用保留引用</b>（同步执行完即清空）。</para>
/// </summary>
public sealed class FramePhaseAccount
{
    private readonly List<Entry> _entries = new(4);

    /// <summary>已记账的通道数。</summary>
    public int Count => _entries.Count;

    /// <summary>按下标读取一条记账。</summary>
    public Entry this[int index] => _entries[index];

    /// <summary>把 <paramref name="items"/> 记到某通道；同通道累加。</summary>
    public void Add(BudgetChannel channel, int items)
    {
        if (items <= 0) return;

        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Channel != channel) continue;
            _entries[i] = new Entry(channel, _entries[i].Items + items);
            return;
        }

        _entries.Add(new Entry(channel, items));
    }

    internal void Reset() => _entries.Clear();

    /// <summary>一条通道记账。</summary>
    public readonly record struct Entry(BudgetChannel Channel, int Items);
}

/// <summary>
/// 相位体：一帧内某相位的全部工作。
/// <para>只允许同步执行；不得抛异常以外的反馈方式（异常按原有致命/非致命语义上抛给宿主）。</para>
/// </summary>
public delegate void FramePhaseHandler(in FramePhaseBudget budget, FramePhaseAccount account);
