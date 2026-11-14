using System.Collections.Generic;

namespace Modules.Hardware.Scheduling;

/// <summary>相位在本帧的执行状态（只承载事实，不表达好坏）。</summary>
public enum FramePhaseStatus
{
    /// <summary>本帧未推进到该相位（例如渲染入口被宿主跳过）。</summary>
    NotRun,

    /// <summary>已执行。</summary>
    Ran,

    /// <summary>额度耗尽 / 降级策略命中，本帧未执行。</summary>
    Skipped,

    /// <summary>并入其他相位执行（例如上传并入编码）；原因见 <see cref="PhaseReport.DegradeReason"/>。</summary>
    Fused,

    /// <summary>相位体被取消：本拍<b>未完成</b>（不是超界、也不是失败）；耗时/条目只是部分量。</summary>
    Cancelled,
}

/// <summary>
/// 单个通道在一帧内的账目（条目数与毫秒数各一套额度）。
/// <para><see cref="Completed"/> 是判据的一部分：未完成（相位被取消）时两套用量都是部分值，
/// 不参与超界判定——「没跑完」与「跑超了」是两件不同的事实。</para>
/// </summary>
public readonly record struct ChannelReport(
    FramePhase Phase,
    BudgetChannel Channel,
    int UsedItems,
    int QuotaItems,
    double UsedMs,
    double QuotaMs,
    bool QuotaDeclared,
    bool Completed)
{
    public bool ItemsOver => QuotaDeclared && Completed && QuotaItems > 0 && UsedItems > QuotaItems;

    public bool TimeOver => QuotaDeclared && Completed && QuotaMs > 0d && UsedMs > QuotaMs;

    public bool Over => ItemsOver || TimeOver;
}

/// <summary>
/// 单相位汇总：声明额度、实测耗时/条目、执行状态与降级原因。
/// <para><see cref="DeclaredLane"/> 是宿主声明的归属标签，**不表示实际执行线程**：
/// 本工程相位体在宿主线程同步执行，读它不得推断「这段跑在另一条车道上」。</para>
/// </summary>
public readonly record struct PhaseReport(
    FramePhase Phase,
    int Items,
    double ElapsedMs,
    int QuotaItems,
    double QuotaMs,
    string DeclaredLane,
    FramePhaseStatus Status,
    string? DegradeReason)
{
    /// <summary>本相位是否执行完成（取消 = 未完成；未完成只留部分量，不作超界判据）。</summary>
    public bool Completed => Status != FramePhaseStatus.Cancelled;

    /// <summary>毫秒超支（额度未声明或未完成时为 false）。</summary>
    public bool TimeOver => Completed && QuotaMs > 0d && ElapsedMs > QuotaMs;

    /// <summary>条目超支（额度未声明或未完成时为 false）。</summary>
    public bool ItemsOver => Completed && QuotaItems > 0 && Items > QuotaItems;

    /// <summary>任一维度超支。</summary>
    public bool Over => TimeOver || ItemsOver;
}

/// <summary>
/// 一帧的结账报告：相位耗时、通道账目、超支清单。
/// <para>只承载事实：不做降级决策，不吞超支；调用方按 <see cref="Overruns"/> /
/// <see cref="PhaseOverruns"/> 决定下一步。</para>
/// </summary>
public sealed class FrameReport
{
    private readonly ChannelReport[] _channels;
    private readonly PhaseReport[] _phases;
    private readonly ChannelReport[] _overruns;
    private readonly PhaseReport[] _phaseOverruns;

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

        var phaseOverruns = new List<PhaseReport>();
        foreach (var phase in phases)
        {
            if (phase.Over)
                phaseOverruns.Add(phase);
        }

        _phaseOverruns = phaseOverruns.ToArray();
    }

    public long FrameIndex { get; }

    public double FrameTargetMs { get; }

    /// <summary>墙钟耗时（自账本 Begin 起算，含宿主在两次推进之间的拍级工作）。</summary>
    public double TotalElapsedMs { get; }

    /// <summary>相位耗时之和（预算判据；与 <see cref="TotalElapsedMs"/> 的差额是宿主拍级工作的耗时）。</summary>
    public double PhaseMsTotal
    {
        get
        {
            double total = 0d;
            foreach (var phase in _phases)
                total += phase.ElapsedMs;
            return total;
        }
    }

    public IReadOnlyList<ChannelReport> Channels => _channels;

    public IReadOnlyList<PhaseReport> Phases => _phases;

    /// <summary>超支或未声明额度的通道（未声明 ≠ 未超支，显式列出）。</summary>
    public IReadOnlyList<ChannelReport> Overruns => _overruns;

    /// <summary>超支的相位（按固定相位序）。</summary>
    public IReadOnlyList<PhaseReport> PhaseOverruns => _phaseOverruns;

    /// <summary>本帧是否推进到了 Present（未推进 = 渲染入口被跳过，不是失败）。</summary>
    public bool ReachedPresent
    {
        get
        {
            foreach (var phase in _phases)
            {
                if (phase.Phase == FramePhase.Present)
                    return phase.Status == FramePhaseStatus.Ran || phase.Status == FramePhaseStatus.Fused;
            }

            return false;
        }
    }

    public bool WithinBudget =>
        PhaseMsTotal <= FrameTargetMs && _overruns.Length == 0 && _phaseOverruns.Length == 0;
}
