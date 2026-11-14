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

        /// <summary>所在相位被取消：用量是部分量，不作超界判据。</summary>
        public bool Incomplete;
    }

    private readonly HardwareProfile _profile;
    private readonly Dictionary<EntryKey, Entry> _entries = new();
    private readonly List<Entry> _order = new();
    private readonly double[] _phaseMs = new double[Enum.GetValues<FramePhase>().Length];
    private readonly int[] _phaseItems = new int[Enum.GetValues<FramePhase>().Length];
    private readonly FramePhaseQuota[] _phaseQuotas = new FramePhaseQuota[Enum.GetValues<FramePhase>().Length];
    private readonly bool[] _phaseQuotaDeclared = new bool[Enum.GetValues<FramePhase>().Length];
    private readonly FramePhaseStatus[] _phaseStatus = new FramePhaseStatus[Enum.GetValues<FramePhase>().Length];
    private readonly string?[] _phaseReasons = new string?[Enum.GetValues<FramePhase>().Length];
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

    /// <summary>
    /// 记账；额度未声明时按"未声明"入账（不抛、不吞，由报告显式暴露）。
    /// <para>耗时只记到通道（通道时间维度的唯一写者）；相位耗时由 <see cref="BeginPhase"/> 计时单写，
    /// 同一毫秒数不会在两处各写一遍。</para>
    /// </summary>
    public void Consume(FramePhase phase, BudgetChannel channel, int items, double elapsedMs)
    {
        if (items < 0)
            throw new ArgumentOutOfRangeException(nameof(items), "记账条目不能为负");
        if (elapsedMs < 0d)
            throw new ArgumentOutOfRangeException(nameof(elapsedMs), "记账耗时不能为负");

        var entry = GetOrAdd(phase, channel);
        entry.UsedItems += items;
        entry.UsedMs += elapsedMs;

        _phaseItems[(int)phase] += items;
    }

    /// <summary>相位计时作用域：Dispose 时按单调时钟把耗时记入该相位。</summary>
    public PhaseScope BeginPhase(FramePhase phase)
    {
        if (_sealed)
            throw new InvalidOperationException("账本已结账，不能开启新相位");
        return new PhaseScope(this, phase);
    }

    /// <summary>相位计时只累加到相位汇总（相位耗时的唯一写者）；通道耗时由 <see cref="Consume"/> 显式落账。</summary>
    internal void EndPhase(FramePhase phase, double elapsedMs)
        => _phaseMs[(int)phase] += elapsedMs;

    /// <summary>帧内已流逝毫秒（单调时钟，自 <see cref="Begin"/> 起算）。</summary>
    public double ElapsedMs => (Stopwatch.GetTimestamp() - _startTicks) * 1000d / Stopwatch.Frequency;

    /// <summary>
    /// 本帧相位耗时之和（毫秒）。预算判据用它而不是墙钟：宿主在两次推进之间做的拍级工作
    /// （持久化/输入/日志）不属于任何相位，混进「帧耗时」会让超额判定失真。
    /// </summary>
    public double PhaseTotalMs
    {
        get
        {
            double total = 0d;
            for (int i = 0; i < _phaseMs.Length; i++)
                total += _phaseMs[i];
            return total;
        }
    }

    /// <summary>某相位已记账的条目数。</summary>
    public int PhaseItems(FramePhase phase) => _phaseItems[(int)phase];

    /// <summary>某相位已记账的毫秒数（<see cref="BeginPhase"/> 计时的唯一落点）。</summary>
    public double PhaseElapsedMs(FramePhase phase) => _phaseMs[(int)phase];

    /// <summary>
    /// 声明某相位在本帧的额度（毫秒/条目/车道标签）。同一相位只允许声明一次；
    /// 声明的主通道同时按条目与毫秒额度登记，供 <see cref="TryReserve"/>、超界判定与报告使用。
    /// </summary>
    public void DeclarePhase(in FramePhaseQuota quota)
    {
        if (_sealed)
            throw new InvalidOperationException("账本已结账，不能声明相位额度");
        if (quota.Items < 0 || quota.Milliseconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(quota), "配额不能为负");

        int index = (int)quota.Phase;
        if (index < 0 || index >= _phaseQuotas.Length)
            throw new ArgumentOutOfRangeException(nameof(quota), $"未知相位 {quota.Phase}");
        if (_phaseQuotaDeclared[index])
            throw new InvalidOperationException($"相位 {quota.Phase} 的额度已声明，不能重复声明");

        _phaseQuotas[index] = quota;
        _phaseQuotaDeclared[index] = true;
        _phaseStatus[index] = FramePhaseStatus.NotRun;

        // 主通道同时登记条目与毫秒两套额度：时间额度不再在声明处被丢弃。
        if (quota.Channel is { } channel)
            Declare(new PhaseQuota(quota.Phase, channel, quota.Items, quota.Milliseconds));
    }

    /// <summary>
    /// 把某相位已记账的全部通道标为「未完成」（相位体被取消）。
    /// <para>取消不是超界：部分耗时/条目保留为事实，但不再进超界分子。</para>
    /// </summary>
    internal void MarkPhaseIncomplete(FramePhase phase)
    {
        for (int i = 0; i < _order.Count; i++)
        {
            if (_order[i].Phase == phase)
                _order[i].Incomplete = true;
        }
    }

    /// <summary>登记相位在本帧的执行状态（Ran / Skipped / Fused）；原因随报告露出。</summary>
    public void NotePhase(FramePhase phase, FramePhaseStatus status, string? reason)
    {
        int index = (int)phase;
        _phaseStatus[index] = status;
        _phaseReasons[index] = reason;
    }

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
                entry.Declared,
                !entry.Incomplete);
        }

        var phases = new PhaseReport[_phaseMs.Length];
        for (int i = 0; i < phases.Length; i++)
        {
            var quota = _phaseQuotas[i];
            phases[i] = new PhaseReport(
                (FramePhase)i,
                _phaseItems[i],
                _phaseMs[i],
                quota.Items,
                quota.Milliseconds,
                quota.Lane,
                _phaseStatus[i],
                _phaseReasons[i]);
        }

        return new FrameReport(frameIndex, _profile.FrameTargetMs, ElapsedMs, channels, phases);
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
