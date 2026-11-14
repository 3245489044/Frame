#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Hardware.Scheduling;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 一次「本拍合成被中止」的登记值：**一个开销量 + 一个原因**（读侧只投影这两件事，禁各写一套）。
/// </summary>
/// <param name="Code">受控原因码（取自状态词表 <c>SurfaceFrameStatusVocabulary</c>，不新造词）。</param>
/// <param name="Detail">结构化明细（<c>键=值;…</c>，禁自由文本）。</param>
/// <param name="CostMs">这次被中止的合成已经付出的墙钟开销（毫秒；「放弃也要有成本」的唯一量化）。</param>
public readonly record struct SurfaceBeatAbandon(string Code, string Detail, double CostMs);

/// <summary>一拍账的只读快照（读侧一次取全，不在读取过程中重新读账）。</summary>
/// <param name="SubBeats">本拍结过账的子拍数（逐卡/批量各一拍；&gt;1 说明这是一次合成里的多次引擎往返）。</param>
/// <param name="FrameIndex">最后一个结账子拍的泵代次（未结账 = -1）。</param>
/// <param name="WithinBudget">全部子拍是否都在预算内（不是「最后一张卡在预算内」）。</param>
/// <param name="Rows">九相位聚合行（逐子拍求和；固定相位序）。</param>
public readonly record struct SurfaceBeatSnapshot(
    int SubBeats,
    long FrameIndex,
    bool WithinBudget,
    IReadOnlyList<PhaseReport> Rows);

/// <summary>
/// 一拍合成账（**所有权 = 这一拍合成**，不是「一卡一账」）：合成入口开拍，帧泵在任意线程回填多次，刷新线程读取。
/// <para>为什么不是线程静态：合成在车道线程、读取在刷新线程；线程静态字段让读者永远拿到本线程的空值，
/// 于是「泵跑过」被写成 <c>source=none</c>——判据在说谎。本对象以**引用**跨线程交接，
/// 读写双方不要求同线程，也不依赖线程亲和性。</para>
/// <para><b>为什么是聚合而不是单值</b>：一次合成会逐卡（分层累加器）或整批调用引擎，
/// 每次调用各自结账一拍。旧实现把每次 <see cref="Publish"/> 覆盖进同一槽 ⇒ 记的是「最后一卡那一拍」，
/// 超支判据也只看最后一张卡（一次 2626 ms 的合成被判「在预算内」）。现在逐相位求和、预算取与。</para>
/// <para>终局只有三种（互斥穷尽，没有第四种）：<b>结账</b> = 至少一次 <see cref="Publish"/>；
/// <b>中止</b> = 有一次 <see cref="Abandon"/> 登记（优先于结账：一拍跑到一半被取消，它没有「最后一卡」可代表）；
/// <b>未观测</b> = 两者都没有——观测缺口本身也是一条事实，不是「什么都没发生」。</para>
/// </summary>
public sealed class SurfaceFrameBeatAccount
{
    private static readonly int PhaseSlots = Enum.GetValues<FramePhase>().Length;

    private readonly object _gate = new();
    private readonly PhaseReport[] _phases = new PhaseReport[PhaseSlots];
    private readonly bool[] _seen = new bool[PhaseSlots];
    private FrameReport? _last;
    private int _subBeats;
    private bool _withinBudget = true;
    private SurfaceBeatAbandon? _abandon;

    /// <summary>最近一次结账的泵报告（null = 本拍泵没有结账）。**子拍语义**，聚合读 <see cref="Capture"/>。</summary>
    public FrameReport? Report => Volatile.Read(ref _last);

    /// <summary>回填一次子拍结账（唯一写点 = 帧泵一拍结束时）。</summary>
    public void Publish(FrameReport report)
    {
        lock (_gate)
        {
            _last = report;
            _subBeats++;
            if (!report.WithinBudget) _withinBudget = false;

            foreach (var row in report.Phases)
            {
                var index = (int)row.Phase;
                if ((uint)index >= (uint)_phases.Length) continue;
                _phases[index] = _seen[index] ? Merge(_phases[index], row) : row;
                _seen[index] = true;
            }
        }
    }

    /// <summary>
    /// 登记本拍合成被中止（**唯一放弃写点**：由合成出口在异常边界上调用一次，先写先得）。
    /// <para>不覆盖已有登记：同一拍被两个出口同时判定（例如取消同时来自车道与外层令牌）时，
    /// 先到的那条就是这次中止的原因，后到的不得改写根因。</para>
    /// </summary>
    public void Abandon(SurfaceBeatAbandon abandon)
    {
        lock (_gate)
        {
            _abandon ??= abandon;
        }
    }

    /// <summary>取走中止登记（一次读取即消费：账的生命周期 = 一拍，拍外不得复读同一事实）。</summary>
    public SurfaceBeatAbandon? ConsumeAbandon()
    {
        lock (_gate)
        {
            var taken = _abandon;
            _abandon = null;
            return taken;
        }
    }

    /// <summary>只读快照（九相位聚合 + 子拍计数 + 预算结论 + 中止登记）。</summary>
    public SurfaceBeatSnapshot Capture()
    {
        lock (_gate)
        {
            var rows = new PhaseReport[_phases.Length];
            for (var i = 0; i < rows.Length; i++)
            {
                // 未见过的相位显式成 NotRun（不是「0 毫秒跑过」）：缺数据不得渲染成 0。
                rows[i] = _seen[i]
                    ? _phases[i]
                    : new PhaseReport(
                        (FramePhase)i, 0, 0d, 0, 0d, string.Empty, FramePhaseStatus.NotRun, null);
            }

            return new SurfaceBeatSnapshot(
                _subBeats,
                _last?.FrameIndex ?? -1,
                _withinBudget,
                rows);
        }
    }

    /// <summary>
    /// 逐子拍合并同一相位：用量与额度**同时相加**。
    /// <para>额度也相加的理由：<see cref="PhaseReport.Over"/> 判的是「用量 &gt; 额度」。一次合成要跑 N 个子拍，
    /// 若只把额度取最大，N 个子拍的耗时和必然撑破单拍额度 ⇒ 聚合本身制造出「超支」假事实；
    /// 两侧同加则「每拍都在额度内」在合并后仍判在额度内，只有真的拍均超支才会显示超支。</para>
    /// </summary>
    private static PhaseReport Merge(PhaseReport left, PhaseReport right)
        => new(
            left.Phase,
            left.Items + right.Items,
            left.ElapsedMs + right.ElapsedMs,
            left.QuotaItems + right.QuotaItems,
            left.QuotaMs + right.QuotaMs,
            string.IsNullOrEmpty(left.DeclaredLane) ? right.DeclaredLane : left.DeclaredLane,
            MergeStatus(left.Status, right.Status),
            string.IsNullOrEmpty(left.DegradeReason) ? right.DegradeReason : left.DegradeReason);

    /// <summary>
    /// 状态合并：取消优先（未完成不能读成跑完）；其次「跑过」优先（任一子拍拍到过就是跑过）；
    /// 其余取后出现的具体状态（Skipped / Fused 等），NotRun 只在两边都未跑时保留。
    /// </summary>
    private static FramePhaseStatus MergeStatus(FramePhaseStatus left, FramePhaseStatus right)
    {
        if (left == FramePhaseStatus.Cancelled || right == FramePhaseStatus.Cancelled)
            return FramePhaseStatus.Cancelled;
        if (left == FramePhaseStatus.Ran || right == FramePhaseStatus.Ran)
            return FramePhaseStatus.Ran;
        if (right == FramePhaseStatus.NotRun) return left;
        return right;
    }
}

/// <summary>
/// 当前拍的账槽：每进入一次合成就换一个新的 <see cref="SurfaceFrameBeatAccount"/>，
/// 「上一拍的账」因此在结构上不可能被当成「本拍的账」读出。
/// </summary>
public static class SurfaceFrameBeatAccounts
{
    private static SurfaceFrameBeatAccount _current = new();

    /// <summary>
    /// 开新的一拍（作废上一拍的账；<c>none</c> 因此只表示本拍真的没跑）。
    /// <para>返回的对象就是这一拍的账：合成侧必须**持有引用**并在自己的出口上登记中止，
    /// 不得经 <see cref="Current"/> 反查——车道被取代时 <see cref="Current"/> 已指向新的一拍，
    /// 反查会把旧拍的放弃写到新拍账上。</para>
    /// </summary>
    public static SurfaceFrameBeatAccount Begin()
    {
        var next = new SurfaceFrameBeatAccount();
        Volatile.Write(ref _current, next);
        return next;
    }

    /// <summary>当前拍账槽（读写都经它，不另行缓存）。</summary>
    public static SurfaceFrameBeatAccount Current => Volatile.Read(ref _current);
}
