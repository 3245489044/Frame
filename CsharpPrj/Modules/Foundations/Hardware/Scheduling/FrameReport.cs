using System.Collections.Generic;

namespace Modules.Hardware.Scheduling;

/// <summary>单个通道在一帧内的账目（条目数与毫秒数各一套额度）。</summary>
public readonly record struct ChannelReport(
    FramePhase Phase,
    BudgetChannel Channel,
    int UsedItems,
    int QuotaItems,
    double UsedMs,
    double QuotaMs,
    bool QuotaDeclared)
{
    public bool ItemsOver => QuotaDeclared && QuotaItems > 0 && UsedItems > QuotaItems;

    public bool TimeOver => QuotaDeclared && QuotaMs > 0d && UsedMs > QuotaMs;

    public bool Over => ItemsOver || TimeOver;
}

/// <summary>单相位汇总（同相位所有通道的耗时与条目合计）。</summary>
public readonly record struct PhaseReport(FramePhase Phase, int Items, double ElapsedMs);

/// <summary>
/// 一帧的结账报告：相位耗时、通道账目、超支清单。
/// <para>只承载事实：不做降级决策，不吞超支；调用方按 <see cref="Overruns"/> 决定下一步。</para>
/// </summary>
public sealed class FrameReport
{
    private readonly ChannelReport[] _channels;
    private readonly PhaseReport[] _phases;
    private readonly ChannelReport[] _overruns;

    internal FrameReport(
        long frameIndex,
        double frameTargetMs,
        double totalElapsedMs,
        ChannelReport[] channels,
        PhaseReport[] phases)
    {
        FrameIndex = frameIndex;
        FrameTargetMs = frameTargetMs;
        TotalElapsedMs = totalElapsedMs;
        _channels = channels;
        _phases = phases;

        var overruns = new List<ChannelReport>();
        foreach (var channel in channels)
        {
            if (channel.Over || !channel.QuotaDeclared)
                overruns.Add(channel);
        }

        _overruns = overruns.ToArray();
    }

    public long FrameIndex { get; }

    public double FrameTargetMs { get; }

    public double TotalElapsedMs { get; }

    public IReadOnlyList<ChannelReport> Channels => _channels;

    public IReadOnlyList<PhaseReport> Phases => _phases;

    /// <summary>超支或未声明额度的通道（未声明 ≠ 未超支，显式列出）。</summary>
    public IReadOnlyList<ChannelReport> Overruns => _overruns;

    public bool WithinBudget => TotalElapsedMs <= FrameTargetMs && _overruns.Length == 0;
}
