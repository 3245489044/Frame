#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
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
/// </summary>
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
    /// <summary>目标达成：有像素、覆盖齐全、无恢复信号、像素已赶上本拍请求。</summary>
    public bool TargetMet => MissingFaces == 0
                             && !NeedsGlassRecovery
                             && !SlotDisabled
                             && StaleFaces == 0;

    /// <summary>存在未结算的回读产物（已提交未回读 / 回读被拒 / 帧泵仍有在途）。</summary>
    public bool HasUnsettledReadback => Absence.SubmittedNotRead > 0
                                        || Absence.ReadbackRejected > 0
                                        || PendingRenders > 0;

    /// <summary>回读背压：本拍已有被拒回读，或帧泵在途超过阈值。</summary>
    public bool ReadbackBackpressured => Absence.ReadbackRejected > 0
                                         || PendingRenders >= SurfaceFrameAdvanceProtocol.BackpressurePendingThreshold;

    /// <summary>进度键：只包含能带来新信息的事实，不含 generation。</summary>
    public SurfaceFrameAdvanceKey Key => new(
        MissingSignature, MissingFaces, Absence.Total, Absence.SubmittedNotRead,
        Absence.ReadbackRejected, PendingRenders, StaleFaces)
    {
        NeedsGlassRecovery = NeedsGlassRecovery,
        SlotDisabled = SlotDisabled,
    };
}

/// <summary>进度比较键（值语义；同键 = 连续多拍没有任何新事实）。</summary>
public readonly record struct SurfaceFrameAdvanceKey(
    long Signature, int MissingFaces, int AbsenceTotal, int SubmittedNotRead, int ReadbackRejected,
    int PendingRenders, int StaleFaces)
{
    /// <summary>玻璃恢复信号；作为附加维度参与 record 判等，保留已发布的七参数构造与解构签名。</summary>
    public bool NeedsGlassRecovery { get; init; }

    /// <summary>槽禁用信号；作为附加维度参与 record 判等，保留已发布的七参数构造与解构签名。</summary>
    public bool SlotDisabled { get; init; }

    /// <summary>
    /// 进度核心是否相同（忽略在途数 / 滞后面数这类随回读抖动的计数）。
    /// <para>停止态下只有核心事实变化才算新信息；仅 <see cref="PendingRenders"/> /
    /// <see cref="StaleFaces"/> 抖动不得重开一集（否则 recovered→halted 空转、episode 反复撞 cap）。</para>
    /// </summary>
    public bool SameProgress(in SurfaceFrameAdvanceKey other)
        => Signature == other.Signature
           && MissingFaces == other.MissingFaces
           && AbsenceTotal == other.AbsenceTotal
           && SubmittedNotRead == other.SubmittedNotRead
           && ReadbackRejected == other.ReadbackRejected
           && NeedsGlassRecovery == other.NeedsGlassRecovery
           && SlotDisabled == other.SlotDisabled;
}

/// <summary>协议中立的载体可见性；WinForms 枚举由载体适配器映射，避免 Share 反向依赖 WinForms。</summary>
public enum SurfaceFrameVisibility
{
    Allow = 0,
    Suppressed = 1,
    EmptyClient = 2,
}

/// <summary>一次判定产生的 episode 迁移；None = 常规推进、保持或同身份重复停止。</summary>
public enum SurfaceFrameEpisodeEvent
{
    None = 0,
    Started = 1,
    Recovered = 2,
    Halted = 3,
    VisibilityChanged = 4,
}

/// <summary>单一 Evaluate 输入；HasSnapshot 与 Facts 分开，使可见性停止不依赖帧快照。</summary>
public readonly record struct SurfaceFrameAdvanceInput(
    SurfaceFrameAdvanceFacts? Facts,
    SurfaceFrameVisibility Visibility,
    bool HasSnapshot,
    long NowMs);

/// <summary>窗口累计判定计数；只由协议在 Finalize 中推进。</summary>
public readonly record struct SurfaceFrameAdvanceCounters(
    long Advance,
    long Hold,
    long Halt,
    long HaltTransitions,
    long RepeatedHalt);

/// <summary>最近一次停止段的不可变事实。AgeMs 只在停止轮询时增长，恢复后为 0。</summary>
public readonly record struct SurfaceFrameHaltState(
    string Reason,
    int MissingFaces,
    long Signature,
    string Absence,
    bool Unresolved,
    long Transitions,
    long Repeated,
    long AgeMs);

/// <summary>一次 Evaluate 的完整结果；宿主不得再回读多个协议属性拼第二份事实。</summary>
public readonly record struct SurfaceFrameAdvanceResult(
    SurfaceFrameAdvanceDecision Decision,
    string Reason,
    SurfaceFrameEpisodeEvent Event,
    long EpisodeId,
    long Tick,
    int IntervalMs,
    int EpisodeBeats,
    int NoProgressBeats,
    int RemainingBudget,
    SurfaceFrameAdvanceFacts? Facts,
    SurfaceFrameVisibility Visibility,
    SurfaceFrameHaltState? Halt,
    SurfaceFrameAdvanceCounters Counters,
    long NowMs)
{
    /// <summary>本次判定新发的调度 lease；非 Advance 为 0。旧回调只能完成自己的 lease。</summary>
    public long ScheduleLease { get; init; }
}

/// <summary>最近 128 拍的诊断记录；不保存渲染后的长 absence 文本或日志 DTO。</summary>
public readonly record struct SurfaceFrameAdvanceTraceEntry(
    long Tick,
    long EpisodeId,
    SurfaceFrameAdvanceDecision Decision,
    string Reason,
    SurfaceFrameEpisodeEvent Event,
    int EpisodeBeats,
    int NoProgressBeats,
    int RemainingBudget,
    long NowMs);

/// <summary>健康面读取的窗口推进快照；值类型字段保证一次读取是一致区间。</summary>
public readonly record struct SurfaceFrameAdvanceSnapshot(
    long EpisodeId,
    long Tick,
    string? LastDecision,
    string? LastReason,
    int IntervalMs,
    int PendingRenders,
    bool Backpressured,
    SurfaceFrameAdvanceCounters Counters,
    SurfaceFrameHaltState? Halt,
    SurfaceFrameVisibility Visibility);

/// <summary>
/// 帧推进协议（唯一所有者）：工作未完成时回答「还要不要再造一拍、什么时候停」。
/// 推进算法、预算、进度键和在途过期均保持既有阈值；本类型同时是 episode 与观测账的唯一状态源。
/// </summary>
public sealed class SurfaceFrameAdvanceProtocol
{
    /// <summary>一次调度的常规间隔（毫秒）。</summary>
    public const int BeatIntervalMs = 200;

    /// <summary>同一事实键连续无进展时的间隔（毫秒）。</summary>
    public const int BackpressureIntervalMs = 1000;

    /// <summary>帧泵在途达到该值即视为回读积压。</summary>
    public const int BackpressurePendingThreshold = 2;

    /// <summary>同一事实键连续无进展的最大推进次数。</summary>
    public const int MaxNoProgressBeats = 8;

    /// <summary>单轮推进总上限。</summary>
    public const int MaxBeatsPerEpisode = 24;

    /// <summary>在途标记的最长有效期。</summary>
    public const int InFlightExpiryMs = 2000;

    private const int TraceCapacity = 128;

    private readonly object _gate = new();
    private readonly Queue<SurfaceFrameAdvanceTraceEntry> _trace = new();

    private int _scheduled;
    private long _scheduledAt;
    private long _scheduleLease;
    private long _leaseSequence;
    private int _nextIntervalMs = BeatIntervalMs;
    private int _episodeBeats;
    private int _noProgressBeats;
    private bool _hasLastKey;
    private SurfaceFrameAdvanceKey _lastKey;

    private bool _halted;
    private bool _hasHaltKey;
    private SurfaceFrameAdvanceKey _haltKey;
    private long _haltEnteredAtMs;

    private bool _hasEpisode;
    private bool _startAnnounced;
    private bool _recoveryPending;
    private long _episodeId;
    private long _episodeRepeatedHalt;
    private long _episodeHaltTransitions;
    private bool _hasHaltSignature;
    private long _lastHaltSignature;
    private long _tick;

    private bool _hasVisibility;
    private SurfaceFrameVisibility _lastVisibility = SurfaceFrameVisibility.Allow;

    private SurfaceFrameAdvanceCounters _counters;
    private SurfaceFrameHaltState? _halt;
    private SurfaceFrameAdvanceSnapshot _snapshot = new(
        0, 0, null, null, BeatIntervalMs, 0, false,
        new SurfaceFrameAdvanceCounters(0, 0, 0, 0, 0), null,
        SurfaceFrameVisibility.Allow);

    /// <summary>本轮已推进拍数。</summary>
    public int EpisodeBeats { get { lock (_gate) return _episodeBeats; } }

    /// <summary>同一事实键连续无进展的拍数。</summary>
    public int NoProgressBeats { get { lock (_gate) return _noProgressBeats; } }

    /// <summary>本轮剩余可推进拍数。</summary>
    public int RemainingBudget => Math.Max(0, MaxBeatsPerEpisode - EpisodeBeats);

    /// <summary>最近一次 Advance 应采用的间隔。</summary>
    public int NextIntervalMs { get { lock (_gate) return _nextIntervalMs; } }

    /// <summary>累计 Advance 次数。</summary>
    public long AdvanceDecisions { get { lock (_gate) return _counters.Advance; } }

    /// <summary>累计 Hold 次数。</summary>
    public long HoldDecisions { get { lock (_gate) return _counters.Hold; } }

    /// <summary>累计 Halt 次数（含同身份重复轮询）。</summary>
    public long HaltDecisions { get { lock (_gate) return _counters.Halt; } }

    /// <summary>停止迁移次数。</summary>
    public long HaltTransitions { get { lock (_gate) return _counters.HaltTransitions; } }

    /// <summary>同原因与事实键的重复停止次数。</summary>
    public long RepeatedHaltDecisions { get { lock (_gate) return _counters.RepeatedHalt; } }

    /// <summary>最近一次停止原因。</summary>
    public string HaltReason { get { lock (_gate) return _halt?.Reason ?? string.Empty; } }

    /// <summary>是否处于停止态。</summary>
    public bool IsHalted { get { lock (_gate) return _halted; } }

    /// <summary>最近一次停止是否仍有未解决缺面或回读。</summary>
    public bool UnresolvedAtHalt { get { lock (_gate) return _halt?.Unresolved ?? false; } }

    /// <summary>最近一次停止时的缺面数。</summary>
    public int HaltMissingFaces { get { lock (_gate) return _halt?.MissingFaces ?? 0; } }

    /// <summary>最近一次停止时的缺面签名。</summary>
    public long HaltSignature { get { lock (_gate) return _halt?.Signature ?? 0; } }

    /// <summary>最近一次停止时的缺面分布。</summary>
    public string HaltAbsence { get { lock (_gate) return _halt?.Absence ?? "absent"; } }

    /// <summary>停止身份：原因 + 签名 + 缺面数 + 分布。</summary>
    public string HaltIdentity
    {
        get
        {
            lock (_gate)
            {
                var halt = _halt;
                return halt is null
                    ? string.Empty
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"{halt.Value.Reason}|{halt.Value.Signature}|{halt.Value.MissingFaces}|{halt.Value.Absence}");
            }
        }
    }

    /// <summary>唯一推进/可见性/episode 判定入口。</summary>
    public SurfaceFrameAdvanceResult Evaluate(in SurfaceFrameAdvanceInput input)
    {
        lock (_gate)
        {
            if (!input.HasSnapshot && input.Visibility == SurfaceFrameVisibility.Allow)
                return CurrentResult(SurfaceFrameAdvanceDecision.Halt, "no-snapshot", SurfaceFrameEpisodeEvent.None, input);

            if (input.Visibility != SurfaceFrameVisibility.Allow)
            {
                Complete();
                var reason = input.Visibility == SurfaceFrameVisibility.Suppressed
                    ? "visibility-hidden"
                    : "client-empty";
                var visibilityChanged = !_hasVisibility || _lastVisibility != input.Visibility;
                _hasVisibility = true;
                _lastVisibility = input.Visibility;

                var evt = visibilityChanged
                    ? SurfaceFrameEpisodeEvent.VisibilityChanged
                    : SurfaceFrameEpisodeEvent.None;
                if (!_hasEpisode)
                {
                    _hasEpisode = true;
                    _episodeId = 1;
                }

                if (!_halted || _halt?.Reason != reason)
                    EnterHalt(reason, null, input.NowMs);
                else
                    _halted = true;

                return Finalize(SurfaceFrameAdvanceDecision.Halt, reason, evt, input);
            }

            _hasVisibility = true;
            _lastVisibility = SurfaceFrameVisibility.Allow;
            return EvaluateCore(input);
        }
    }

    /// <summary>旧公共入口的薄兼容门面；新代码必须使用 Evaluate。</summary>
    public SurfaceFrameAdvanceDecision Decide(in SurfaceFrameAdvanceFacts facts, out string reason)
        => Decide(facts, out reason, out _);

    /// <summary>判定并返回本次 Advance 的调度 lease；Hold/Halt 时为 0。</summary>
    public SurfaceFrameAdvanceDecision Decide(
        in SurfaceFrameAdvanceFacts facts, out string reason, out long scheduleLease)
    {
        var result = Evaluate(new SurfaceFrameAdvanceInput(
            facts, SurfaceFrameVisibility.Allow, true, facts.NowMs));
        reason = result.Reason;
        scheduleLease = result.ScheduleLease;
        return result.Decision;
    }

    private SurfaceFrameAdvanceResult EvaluateCore(in SurfaceFrameAdvanceInput input)
    {
        var facts = input.Facts ?? throw new ArgumentException(
            "HasSnapshot=true 且 Visibility=Allow 时必须提供 Facts", nameof(input));
        var key = facts.Key;
        var targetMet = facts.DeclaresGlass && facts.TargetMet && !facts.HasUnsettledReadback;
        var haltReason = !facts.DeclaresGlass ? "no-glass" : targetMet ? "target-met" : string.Empty;

        if (!_hasEpisode)
        {
            _hasEpisode = true;
            _episodeId = 1;
        }

        // 同一次停止的重复轮询：不重置轮次、不增加迁移数。
        if (_halted)
        {
            var sameReason = _halt?.Reason switch
            {
                "target-met" => targetMet,
                "no-glass" => !facts.DeclaresGlass,
                "no-progress" or "episode-cap" => haltReason.Length == 0,
                _ => false,
            };
            if (_hasHaltKey && sameReason && key == _haltKey)
                return Finalize(SurfaceFrameAdvanceDecision.Halt, _halt?.Reason ?? haltReason, SurfaceFrameEpisodeEvent.None, input);

            // unresolved 停止按缺面签名熔断：固定缺失集合下回读计数抖动不再重开 episode，
            // 同一 signature 只保留已发出的终态（除非目标达成 / 无玻璃 / 签名变化）。
            if (_halt is { Unresolved: true } unresolvedHalt
                && unresolvedHalt.Reason is "no-progress" or "episode-cap"
                && facts.DeclaresGlass
                && !targetMet
                && unresolvedHalt.Signature == facts.MissingSignature)
            {
                _haltKey = key;
                return Finalize(SurfaceFrameAdvanceDecision.Halt, unresolvedHalt.Reason, SurfaceFrameEpisodeEvent.None, input);
            }

            // 停止态下只有进度核心变化（缺面签名/缺面数/缺面分布/恢复信号）才算新事实；
            // 仅 PendingRenders / StaleFaces 抖动时保持停止态（只刷新键），不重开 episode。
            if (_hasHaltKey && sameReason && _haltKey.SameProgress(key))
            {
                _haltKey = key;
                return Finalize(SurfaceFrameAdvanceDecision.Halt, _halt?.Reason ?? haltReason, SurfaceFrameEpisodeEvent.None, input);
            }

            _halted = false;
            _hasHaltKey = false;
            _episodeBeats = 0;
            _noProgressBeats = 0;
            _hasLastKey = false;
            _episodeRepeatedHalt = 0;
            _recoveryPending = _hasEpisode;
        }

        if (haltReason.Length > 0)
            return Stop(haltReason, key, facts, input);

        var isNewKey = !_hasLastKey || key != _lastKey;
        if (isNewKey)
        {
            _lastKey = key;
            _hasLastKey = true;
            _noProgressBeats = 0;
        }

        if (_episodeBeats >= MaxBeatsPerEpisode)
            return Stop("episode-cap", key, facts, input);

        if (_noProgressBeats >= MaxNoProgressBeats)
            return Stop("no-progress", key, facts, input);

        if (_scheduled != 0 && facts.NowMs - _scheduledAt > InFlightExpiryMs)
            ReleaseScheduleLocked(Interlocked.Read(ref _scheduleLease));

        if (_scheduled != 0)
            return Finalize(SurfaceFrameAdvanceDecision.Hold, "in-flight", SurfaceFrameEpisodeEvent.None, input);

        var lease = ++_leaseSequence;
        _scheduled = 1;
        _scheduleLease = lease;
        _scheduledAt = facts.NowMs;
        _episodeBeats++;
        if (!isNewKey) _noProgressBeats++;

        var reason = facts.HasUnsettledReadback ? "unsettled-readback" : "target-unmet";
        _nextIntervalMs = isNewKey ? BeatIntervalMs : BackpressureIntervalMs;
        return Finalize(SurfaceFrameAdvanceDecision.Advance, reason, SurfaceFrameEpisodeEvent.None, input) with
        {
            ScheduleLease = lease,
        };
    }

    private SurfaceFrameAdvanceResult Stop(
        string reason,
        in SurfaceFrameAdvanceKey key,
        in SurfaceFrameAdvanceFacts facts,
        in SurfaceFrameAdvanceInput input)
    {
        EnterHalt(reason, key, input.NowMs, facts);
        _recoveryPending = false;
        return Finalize(SurfaceFrameAdvanceDecision.Halt, reason, SurfaceFrameEpisodeEvent.Halted, input);
    }

    private void EnterHalt(
        string reason,
        SurfaceFrameAdvanceKey? key,
        long nowMs,
        SurfaceFrameAdvanceFacts? facts = null)
    {
        var changed = !_halted || _halt?.Reason != reason;
        _halted = true;
        _hasHaltKey = key.HasValue;
        if (key is { } haltKey) _haltKey = haltKey;

        var signature = facts?.MissingSignature ?? 0;
        if (!_hasHaltSignature || _lastHaltSignature != signature)
        {
            _episodeHaltTransitions = 0;
            _hasHaltSignature = true;
            _lastHaltSignature = signature;
        }

        if (changed)
        {
            _haltEnteredAtMs = nowMs;
            _counters = _counters with { HaltTransitions = _counters.HaltTransitions + 1 };
            _episodeHaltTransitions++;
        }

        var unresolved = facts is { } f && (f.MissingFaces > 0
                                             || f.HasUnsettledReadback
                                             || f.NeedsGlassRecovery
                                             || f.SlotDisabled
                                             || f.StaleFaces > 0);
        _halt = new SurfaceFrameHaltState(
            reason,
            facts?.MissingFaces ?? 0,
            signature,
            facts?.Absence.Render() ?? "absent",
            unresolved,
            _episodeHaltTransitions,
            _episodeRepeatedHalt,
            0);

        _hasLastKey = false;
        ReleaseScheduleLocked(_scheduleLease);
        _episodeBeats = 0;
        _noProgressBeats = 0;
        _nextIntervalMs = BeatIntervalMs;
    }

    private SurfaceFrameAdvanceResult Finalize(
        SurfaceFrameAdvanceDecision decision,
        string reason,
        SurfaceFrameEpisodeEvent evt,
        in SurfaceFrameAdvanceInput input)
    {
        _tick++;
        switch (decision)
        {
            case SurfaceFrameAdvanceDecision.Advance:
                _counters = _counters with { Advance = _counters.Advance + 1 };
                // recovered 只在缺面清零且回读已结算时成立；target-unmet 单独推进，不冒用 recovered。
                if (_recoveryPending && input.Facts is { } advanceFacts
                    && advanceFacts.MissingFaces == 0 && !advanceFacts.HasUnsettledReadback)
                {
                    _episodeId++;
                    _episodeRepeatedHalt = 0;
                    _episodeHaltTransitions = 0;
                    _hasHaltSignature = false;
                    _startAnnounced = true;
                    evt = SurfaceFrameEpisodeEvent.Recovered;
                    _recoveryPending = false;
                }
                else if (!_startAnnounced)
                {
                    evt = SurfaceFrameEpisodeEvent.Started;
                    _startAnnounced = true;
                }
                break;
            case SurfaceFrameAdvanceDecision.Hold:
                _counters = _counters with { Hold = _counters.Hold + 1 };
                break;
            case SurfaceFrameAdvanceDecision.Halt:
                _counters = _counters with { Halt = _counters.Halt + 1 };
                if (evt == SurfaceFrameEpisodeEvent.None)
                {
                    _counters = _counters with { RepeatedHalt = _counters.RepeatedHalt + 1 };
                    _episodeRepeatedHalt++;
                }
                break;
        }

        if (_halt is { } halt)
        {
            var age = _halted ? Math.Max(0, input.NowMs - _haltEnteredAtMs) : 0;
            _halt = halt with
            {
                // 按缺失签名/集计数：签名变化或新 episode 重开时清零；全局 HaltTransitions 保留累计。
                Transitions = _episodeHaltTransitions,
                Repeated = _episodeRepeatedHalt,
                AgeMs = age,
            };
        }

        var facts = input.Facts;
        _snapshot = new SurfaceFrameAdvanceSnapshot(
            _episodeId,
            _tick,
            decision.ToString().ToLowerInvariant(),
            reason,
            _nextIntervalMs,
            facts?.PendingRenders ?? 0,
            facts?.ReadbackBackpressured ?? false,
            _counters,
            _halt,
            input.Visibility);

        var trace = new SurfaceFrameAdvanceTraceEntry(
            _tick,
            _episodeId,
            decision,
            reason,
            evt,
            _episodeBeats,
            _noProgressBeats,
            Math.Max(0, MaxBeatsPerEpisode - _episodeBeats),
            input.NowMs);
        _trace.Enqueue(trace);
        while (_trace.Count > TraceCapacity) _trace.Dequeue();

        return ResultOf(decision, reason, evt, input);
    }

    private SurfaceFrameAdvanceResult CurrentResult(
        SurfaceFrameAdvanceDecision decision,
        string reason,
        SurfaceFrameEpisodeEvent evt,
        in SurfaceFrameAdvanceInput input)
        => ResultOf(decision, reason, evt, input);

    private SurfaceFrameAdvanceResult ResultOf(
        SurfaceFrameAdvanceDecision decision,
        string reason,
        SurfaceFrameEpisodeEvent evt,
        in SurfaceFrameAdvanceInput input)
        => new(
            decision,
            reason,
            evt,
            _episodeId,
            _tick,
            _nextIntervalMs,
            _episodeBeats,
            _noProgressBeats,
            Math.Max(0, MaxBeatsPerEpisode - _episodeBeats),
            input.Facts,
            input.Visibility,
            _halt,
            _counters,
            input.NowMs);

    /// <summary>兼容入口：无条件释放当前调度（仅用于没有 lease 的旧调用方）。</summary>
    public void Complete()
    {
        lock (_gate) ReleaseScheduleLocked(_scheduleLease);
    }

    /// <summary>只有当前 lease 的回调能完成调度；旧回调不能清掉新一代在途标记。</summary>
    public bool Complete(long scheduleLease)
    {
        if (scheduleLease <= 0) return false;
        lock (_gate)
        {
            if (_scheduled == 0 || _scheduleLease != scheduleLease) return false;
            ReleaseScheduleLocked(scheduleLease);
            return true;
        }
    }

    private void ReleaseScheduleLocked(long scheduleLease)
    {
        if (_scheduleLease == scheduleLease) _scheduled = 0;
    }

    /// <summary>一致的窗口摘要快照；纯读、不改变计数。</summary>
    public SurfaceFrameAdvanceSnapshot Snapshot()
    {
        lock (_gate) return _snapshot;
    }

    /// <summary>复制最近至多 128 拍；纯读、不重置账本。</summary>
    public IReadOnlyList<SurfaceFrameAdvanceTraceEntry> ExportTrace()
    {
        lock (_gate) return _trace.ToArray();
    }
}
