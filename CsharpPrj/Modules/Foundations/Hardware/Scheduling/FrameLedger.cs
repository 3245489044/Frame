using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 一帧预算账本：按相位/通道记账并结账。
/// <para>数值额度来自 <see cref="PhaseQuota"/>（宿主显式给出），本类型不内置任何业务数字；
/// 未声明的通道在 <see cref="FrameReport"/> 中显式标为未声明，不退化为"无限额度"。</para>
/// <para>不做跨帧结转：<see cref="Begin"/> 每帧新建，超支只在本帧可见，不允许静默借用下一帧。</para>
/// </summary>
public sealed class FrameLedger
{
    private readonly struct EntryKey : IEquatable<EntryKey>
    {
        public EntryKey(FramePhase phase, BudgetChannel channel)
        {
            Phase = phase;
            Channel = channel;
        }

        public FramePhase Phase { get; }

        public BudgetChannel Channel { get; }

        public bool Equals(EntryKey other) => Phase == other.Phase && Channel == other.Channel;

        public override bool Equals(object? obj) => obj is EntryKey other && Equals(other);

        public override int GetHashCode() => ((int)Phase * 397) ^ (int)Channel;
    }

    private sealed class Entry
    {
        public FramePhase Phase;
        public BudgetChannel Channel;
        public int QuotaItems;
        public double QuotaMs;
        public bool Declared;
        public int UsedItems;
        public double UsedMs;
    }

    private readonly HardwareProfile _profile;
    private readonly Dictionary<EntryKey, Entry> _entries = new();
    private readonly List<Entry> _order = new();
    private readonly double[] _phaseMs = new double[Enum.GetValues<FramePhase>().Length];
    private readonly int[] _phaseItems = new int[Enum.GetValues<FramePhase>().Length];
    private readonly long _startTicks;
    private bool _sealed;

    private FrameLedger(in HardwareProfile profile)
    {
        _profile = profile;
        _startTicks = Stopwatch.GetTimestamp();
    }

    public static FrameLedger Begin(in HardwareProfile profile)
        => new(profile);

    public static FrameLedger Begin(in HardwareProfile profile, ReadOnlySpan<PhaseQuota> quotas)
    {
        var ledger = new FrameLedger(profile);
        foreach (var quota in quotas)
            ledger.Declare(quota);
        return ledger;
    }

    public HardwareProfile Profile => _profile;

    /// <summary>声明额度；同一相位+通道重复声明时以最后一次为准（单一写者由调用方保证）。</summary>
    public void Declare(in PhaseQuota quota)
    {
        if (quota.Items < 0 || quota.Milliseconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(quota), "配额不能为负");

        var entry = GetOrAdd(quota.Phase, quota.Channel);
        entry.QuotaItems = quota.Items;
        entry.QuotaMs = quota.Milliseconds;
        entry.Declared = true;
    }

    /// <summary>
    /// 申请再消费 <paramref name="items"/> 项：额度足够返回 true；额度未声明或无余量返回 false。
    /// <para>本方法只判定，不记账；记账由 <see cref="Consume"/> 完成。</para>
    /// </summary>
    public bool TryReserve(FramePhase phase, BudgetChannel channel, int items, double milliseconds)
    {
        if (items < 0 || milliseconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(items), "申请量不能为负");

        if (!_entries.TryGetValue(new EntryKey(phase, channel), out var entry) || !entry.Declared)
            return false;

        bool itemsOk = entry.QuotaItems <= 0 || entry.UsedItems + items <= entry.QuotaItems;
        bool msOk = entry.QuotaMs <= 0d || entry.UsedMs + milliseconds <= entry.QuotaMs;
        return itemsOk && msOk;
    }

    /// <summary>记账；额度未声明时按"未声明"入账（不抛、不吞，由报告显式暴露）。</summary>
    public void Consume(FramePhase phase, BudgetChannel channel, int items, double elapsedMs)
    {
        if (items < 0)
            throw new ArgumentOutOfRangeException(nameof(items), "记账条目不能为负");
        if (elapsedMs < 0d)
            throw new ArgumentOutOfRangeException(nameof(elapsedMs), "记账耗时不能为负");

        var entry = GetOrAdd(phase, channel);
        entry.UsedItems += items;
        entry.UsedMs += elapsedMs;

        int phaseIndex = (int)phase;
        _phaseItems[phaseIndex] += items;
        _phaseMs[phaseIndex] += elapsedMs;
    }

    /// <summary>相位计时作用域：Dispose 时按单调时钟把耗时记入该相位。</summary>
    public PhaseScope BeginPhase(FramePhase phase)
    {
        if (_sealed)
            throw new InvalidOperationException("账本已结账，不能开启新相位");
        return new PhaseScope(this, phase);
    }

    /// <summary>相位计时只累加到相位汇总，不虚构通道账目（避免把耗时记到无关通道）。</summary>
    internal void EndPhase(FramePhase phase, double elapsedMs)
        => _phaseMs[(int)phase] += elapsedMs;

    /// <summary>
    /// 结账：产出不可变报告。同一账本只允许结账一次（重复结账即状态不一致，直接抛）。
    /// </summary>
    public FrameReport Seal(long frameIndex)
    {
        if (_sealed)
            throw new InvalidOperationException("账本已结账，不能重复 Seal");
        _sealed = true;

        var channels = new ChannelReport[_order.Count];
        for (int i = 0; i < _order.Count; i++)
        {
            var entry = _order[i];
            channels[i] = new ChannelReport(
                entry.Phase,
                entry.Channel,
                entry.UsedItems,
                entry.QuotaItems,
                entry.UsedMs,
                entry.QuotaMs,
                entry.Declared);
        }

        var phases = new PhaseReport[_phaseMs.Length];
        for (int i = 0; i < phases.Length; i++)
            phases[i] = new PhaseReport((FramePhase)i, _phaseItems[i], _phaseMs[i]);

        double totalMs = (Stopwatch.GetTimestamp() - _startTicks) * 1000d / Stopwatch.Frequency;
        return new FrameReport(frameIndex, _profile.FrameTargetMs, totalMs, channels, phases);
    }

    private Entry GetOrAdd(FramePhase phase, BudgetChannel channel)
    {
        var key = new EntryKey(phase, channel);
        if (_entries.TryGetValue(key, out var existing))
            return existing;

        var entry = new Entry { Phase = phase, Channel = channel };
        _entries.Add(key, entry);
        _order.Add(entry);
        return entry;
    }

    /// <summary>相位计时作用域；只允许沿创建它的账本结账前使用。</summary>
    public readonly struct PhaseScope : IDisposable
    {
        private readonly FrameLedger _owner;
        private readonly FramePhase _phase;
        private readonly long _startTicks;

        internal PhaseScope(FrameLedger owner, FramePhase phase)
        {
            _owner = owner;
            _phase = phase;
            _startTicks = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - _startTicks) * 1000d / Stopwatch.Frequency;
            _owner.EndPhase(_phase, elapsedMs);
        }
    }
}
