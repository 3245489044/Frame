#nullable enable

using System;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>一次推进判定的三种结论（未命中一律显式，不由调用方猜）。</summary>
public enum SurfaceFrameAdvanceDecision
{
    /// <summary>已有一发在途，本拍不重复排队。</summary>
    Hold = 0,

    /// <summary>需要造一拍：调用方必须在 <see cref="SurfaceFrameAdvanceProtocol.BeatIntervalMs"/> 后标脏重采。</summary>
    Advance = 1,

    /// <summary>本拍不需要再造拍（目标达成 / 有界停止 / 没有玻璃工作）。</summary>
    Halt = 2,
}

/// <summary>
/// 帧推进的事实输入（一次性结构事实；由宿主从快照与帧泵投影，协议不读全局状态）。
/// <para>拆成事实而不是回调：同一帧的判据输入只取一次，避免「判据读到的缺面数」与「日志里的缺面数」不同源。</para>
/// </summary>
/// <param name="DeclaresGlass">本帧身份轴仍是玻璃（<c>SurfaceGlassSpec.IsGlass</c>：声明 × 档位，内容态不参与）；false ⇒ 无需推进。</param>
/// <param name="MissingFaces">本帧缺面卡数。</param>
/// <param name="MissingSignature">缺面集合签名（卡键 + 环节）。</param>
/// <param name="Absence">缺面五类分布（未结算回读的判据来源）。</param>
/// <param name="PendingRenders">帧泵在途（已记未就绪、等跨拍重试）的键数。</param>
/// <param name="StaleFaces">本拍交给上屏的卡面里像素仍来自更早提交的卡数（面回执判据）。</param>
/// <param name="NeedsGlassRecovery">帧级降级是否含页场不可用 / 玻璃槽不支持。</param>
/// <param name="SlotDisabled">上一拍是否有玻璃槽被逐槽禁用。</param>
/// <param name="NowMs">判定时刻（<see cref="Environment.TickCount64"/> 口径；在途过期判据）。</param>
public readonly record struct SurfaceFrameAdvanceFacts(
    bool DeclaresGlass,
    int MissingFaces,
    long MissingSignature,
    SurfaceFaceAbsenceCounts Absence,
    int PendingRenders,
    int StaleFaces,
    bool NeedsGlassRecovery,
    bool SlotDisabled,
    long NowMs)
{
    /// <summary>目标达成：有像素、覆盖齐全、无恢复信号、**像素已赶上本拍请求**。</summary>
    public bool TargetMet => MissingFaces == 0
                             && !NeedsGlassRecovery
                             && !SlotDisabled
                             && StaleFaces == 0;

    /// <summary>存在未结算的回读产物（已提交未回读 / 回读被拒 / 帧泵仍有在途）。</summary>
    public bool HasUnsettledReadback => Absence.SubmittedNotRead > 0
                                        || Absence.ReadbackRejected > 0
                                        || PendingRenders > 0;

    /// <summary>
    /// 回读背压：本拍已有被拒回读，或帧泵在途超过阈值。积压期间继续按常规间隔加拍
    /// 只会重复「提交—拒绝—发布上一帧」，因此推进间隔退化为
    /// <see cref="SurfaceFrameAdvanceProtocol.BackpressureIntervalMs"/>。
    /// </summary>
    public bool ReadbackBackpressured => Absence.ReadbackRejected > 0
                                         || PendingRenders >= SurfaceFrameAdvanceProtocol.BackpressurePendingThreshold;

    /// <summary>进度键：只包含「这一拍能带来新信息」的事实，不含 generation（每拍必变，不能当进度）。</summary>
    public SurfaceFrameAdvanceKey Key => new(
        MissingSignature, MissingFaces, Absence.Total, Absence.SubmittedNotRead,
        Absence.ReadbackRejected, PendingRenders, StaleFaces);
}

/// <summary>进度比较键（值语义；同键 = 连续多拍没有任何新事实）。</summary>
public readonly record struct SurfaceFrameAdvanceKey(
    long Signature, int MissingFaces, int AbsenceTotal, int SubmittedNotRead, int ReadbackRejected,
    int PendingRenders, int StaleFaces);

/// <summary>
/// 帧推进协议（**唯一所有者**）：工作未完成时，由它回答「还要不要再造一拍、什么时候停」。
/// <para>为什么需要：合成按需触发，空闲后不会自己再跑；缺面/已就绪未结算的回读帧因此停在屏上。
/// 跳过闸只能作废「跳过」，不能凭空造拍。</para>
/// <para>为什么必须唯一：旧实现有两份补踢（上屏宿主静态 CWT + 刷新宿主实例），预算与在途互不感知，
/// 同判据却可能各烧一遍。预算/进度/在途只在本类型内推进。</para>
/// <para>停止条件（三条，均可复算）：目标达成；同一事实键连续 <see cref="MaxNoProgressBeats"/> 拍；
/// 单轮推进达到 <see cref="MaxBeatsPerEpisode"/> 拍。停止后只在事实键变化时重开一轮，
/// 因此「回读结算 / 槽恢复 / 缺面集合变化」仍会继续推进。</para>
/// </summary>
public sealed class SurfaceFrameAdvanceProtocol
{
    /// <summary>一次调度的常规间隔（毫秒）：跨过引擎/呈现的瞬态，又不让恢复延迟成为可感卡顿。</summary>
    public const int BeatIntervalMs = 200;

    /// <summary>
    /// 同一事实键**连续无进展**时的间隔（毫秒）：有进展就按常规节拍走。
    /// <para>旧判据是全局「在途数 ≥ 2」，23 卡页面在多卡并行在途时恒成立 ⇒ 整页被压到 1fps。
    /// 现在只由「本拍是否带来新事实」（<see cref="SurfaceFrameAdvanceKey"/> 是否变化）决定，
    /// 与在途总数解耦；在途仍计入 <see cref="SurfaceFrameAdvanceFacts.ReadbackBackpressured"/> 供观测。</para>
    /// </summary>
    public const int BackpressureIntervalMs = 1000;

    /// <summary>帧泵在途达到该值即视为回读积压（与「被拒回读」同一条背压判据）。</summary>
    public const int BackpressurePendingThreshold = 2;

    /// <summary>同一事实键连续无进展的最大推进次数：到此停止，避免永久重绘。</summary>
    public const int MaxNoProgressBeats = 8;

    /// <summary>单轮推进总上限（有进度也不突破）：防止输入持续抖动导致无限拍。</summary>
    public const int MaxBeatsPerEpisode = 24;

    /// <summary>在途标记的最长有效期：投递被丢弃时按过期释放，避免永久 Hold。</summary>
    public const int InFlightExpiryMs = 2000;

    private int _scheduled;
    private long _scheduledAt;
    private int _nextIntervalMs = BeatIntervalMs;
    // 决策计数（周期账导出用；只增，不参与判定）：回答「一共问了几拍、造了几拍、停了几拍」。
    private long _advanceDecisions;
    private long _holdDecisions;
    private long _haltDecisions;
    private int _episodeBeats;
    private int _noProgressBeats;
    private bool _hasLastKey;
    private SurfaceFrameAdvanceKey _lastKey;
    private bool _halted;
    private bool _hasHaltKey;
    private SurfaceFrameAdvanceKey _haltKey;
    private string _haltReason = string.Empty;

    /// <summary>本轮已推进拍数。</summary>
    public int EpisodeBeats => Volatile.Read(ref _episodeBeats);

    /// <summary>同一事实键连续无进展的拍数。</summary>
    public int NoProgressBeats => Volatile.Read(ref _noProgressBeats);

    /// <summary>本轮剩余可推进拍数（诊断用；0 = 已用尽）。</summary>
    public int RemainingBudget => Math.Max(0, MaxBeatsPerEpisode - Volatile.Read(ref _episodeBeats));

    /// <summary>
    /// 最近一次 <see cref="Decide"/> 判为 <see cref="SurfaceFrameAdvanceDecision.Advance"/> 时应采用的间隔（毫秒）。
    /// <para>单一所有者：间隔由协议决定，调用方不再用「全局在途数」二次选择（见 <see cref="BackpressureIntervalMs"/>）。</para>
    /// </summary>
    public int NextIntervalMs => Volatile.Read(ref _nextIntervalMs);

    /// <summary>本实例累计返回 <see cref="SurfaceFrameAdvanceDecision.Advance"/> 的次数（周期账导出用）。</summary>
    public long AdvanceDecisions => Interlocked.Read(ref _advanceDecisions);

    /// <summary>本实例累计返回 <see cref="SurfaceFrameAdvanceDecision.Hold"/> 的次数（在途未落地）。</summary>
    public long HoldDecisions => Interlocked.Read(ref _holdDecisions);

    /// <summary>本实例累计返回 <see cref="SurfaceFrameAdvanceDecision.Halt"/> 的次数（本拍不需要再造拍）。</summary>
    public long HaltDecisions => Interlocked.Read(ref _haltDecisions);

    /// <summary>最近一次停止或复位的判据原因码（诊断用；空 = 从未判定）。</summary>
    public string HaltReason => _haltReason;

    /// <summary>是否处于停止态（诊断用）。</summary>
    public bool IsHalted => _halted;

    /// <summary>
    /// 本拍是否应发起一次推进。返回 <see cref="SurfaceFrameAdvanceDecision.Advance"/> 时，
    /// 调用方必须在 <see cref="BeatIntervalMs"/> 后标脏重采，并在调度落地后调用 <see cref="Complete"/>。
    /// </summary>
    /// <param name="facts">本拍事实（由快照与帧泵投影一次）。</param>
    /// <param name="reason">判据原因码（固定词表；日志与验收读它）。</param>
    public SurfaceFrameAdvanceDecision Decide(in SurfaceFrameAdvanceFacts facts, out string reason)
    {
        if (!facts.DeclaresGlass)
        {
            ResetEpisode("no-glass");
            reason = "no-glass";
            Interlocked.Increment(ref _haltDecisions);
            return SurfaceFrameAdvanceDecision.Halt;
        }

        if (facts.TargetMet && !facts.HasUnsettledReadback)
        {
            ResetEpisode("target-met");
            reason = "target-met";
            Interlocked.Increment(ref _haltDecisions);
            return SurfaceFrameAdvanceDecision.Halt;
        }

        var key = facts.Key;
        // 停止态：只有「新的事实键」才重开一轮；同键重复问不再烧预算（这就是永久锁死的解）。
        if (_halted)
        {
            if (_hasHaltKey && key == _haltKey)
            {
                reason = _haltReason;
                Interlocked.Increment(ref _haltDecisions);
                return SurfaceFrameAdvanceDecision.Halt;
            }

            _halted = false;
            _hasHaltKey = false;
            _episodeBeats = 0;
            _noProgressBeats = 0;
            _hasLastKey = false;
        }

        var isNewKey = !_hasLastKey || key != _lastKey;
        if (isNewKey)
        {
            _lastKey = key;
            _hasLastKey = true;
            _noProgressBeats = 0;
        }

        if (Volatile.Read(ref _episodeBeats) >= MaxBeatsPerEpisode)
        {
            Halt("episode-cap", key);
            reason = "episode-cap";
            Interlocked.Increment(ref _haltDecisions);
            return SurfaceFrameAdvanceDecision.Halt;
        }

        if (Volatile.Read(ref _noProgressBeats) >= MaxNoProgressBeats)
        {
            Halt("no-progress", key);
            reason = "no-progress";
            Interlocked.Increment(ref _haltDecisions);
            return SurfaceFrameAdvanceDecision.Halt;
        }

        // 在途检查放在进度计数之前：调度未落地时重复问不应烧预算。
        // 投递可能被 UI 消息泵丢弃（窗口销毁/消息被吞）⇒ 超过有效期按过期释放，否则会永久 Hold。
        if (Volatile.Read(ref _scheduled) != 0
            && facts.NowMs - Volatile.Read(ref _scheduledAt) > InFlightExpiryMs)
        {
            Interlocked.Exchange(ref _scheduled, 0);
        }

        if (Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0)
        {
            reason = "in-flight";
            Interlocked.Increment(ref _holdDecisions);
            return SurfaceFrameAdvanceDecision.Hold;
        }

        Volatile.Write(ref _scheduledAt, facts.NowMs);
        Interlocked.Increment(ref _episodeBeats);
        // 事实键变化 = 有进度（不累计无进展）；同键重复推进才累计，供有界停止使用。
        if (!isNewKey) Interlocked.Increment(ref _noProgressBeats);

        reason = facts.HasUnsettledReadback ? "unsettled-readback" : "target-unmet";
        // 节拍只由「本拍是否带来新事实」决定：新键 ⇒ 常规间隔；同键重复 ⇒ 拉长（避免空转）。
        Volatile.Write(ref _nextIntervalMs, isNewKey ? BeatIntervalMs : BackpressureIntervalMs);
        Interlocked.Increment(ref _advanceDecisions);
        return SurfaceFrameAdvanceDecision.Advance;
    }

    /// <summary>一次推进已落地（无论是否真的触发重采），释放在途标记。</summary>
    public void Complete() => Interlocked.Exchange(ref _scheduled, 0);

    private void Halt(string reason, in SurfaceFrameAdvanceKey key)
    {
        _halted = true;
        _hasHaltKey = true;
        _haltKey = key;
        _haltReason = reason;
        Interlocked.Exchange(ref _scheduled, 0);
    }

    private void ResetEpisode(string reason)
    {
        _halted = false;
        _hasHaltKey = false;
        _haltReason = reason;
        _hasLastKey = false;
        Interlocked.Exchange(ref _episodeBeats, 0);
        Interlocked.Exchange(ref _noProgressBeats, 0);
        Volatile.Write(ref _nextIntervalMs, BeatIntervalMs);
        Interlocked.Exchange(ref _scheduled, 0);
    }
}
