#nullable enable

using System;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 呈现接管的裁决结果（L2 §5.5）：申请 ≠ 接管，接管必须由快照三面共同判定。
/// </summary>
public enum SurfacePresentAcceptance
{
    /// <summary>可接管：本拍产图、卡面齐全、落笔仍与钉同代。</summary>
    Accepted = 0,

    /// <summary>落后代：贴上一张已知正确图（<b>不计缺失、不复位呈现模型</b>）。</summary>
    AgedReuse = 1,

    /// <summary>不可接管：原因见 <see cref="SurfacePresentVerdict.Reject"/>。</summary>
    Rejected = 2,
}

/// <summary>接管被拒的原因档（与原因码一一对应；枚举值只增）。</summary>
public enum SurfacePresentReject
{
    /// <summary>未拒绝。</summary>
    None = 0,

    /// <summary>本拍没有可判定的上屏机会（UI 没给过机会 ≠ 交付失败）。</summary>
    NoOpportunity = 1,

    /// <summary>没有快照（未被生产 / 已卸载）⇒ 无图。</summary>
    NoSnapshot = 2,

    /// <summary>本拍是阻断帧（后端/模块失败），不得充当接管证据。</summary>
    Blocked = 3,

    /// <summary>有帧但没有任何可消费像素（完整度 = Absent）。</summary>
    NoImage = 4,
}

/// <summary>呈现接管原因码的唯一字面量来源（日志/证据只读这里，禁各处手写）。</summary>
public static class SurfacePresentReason
{
    /// <summary>接管成立。</summary>
    public const string Accepted = "present-accepted";

    /// <summary>落后代贴旧图。</summary>
    public const string Aged = "present-aged-generation";

    /// <summary>没有上屏机会（不计缺失）。</summary>
    public const string NoOpportunity = "present-no-opportunity";

    /// <summary>无快照。</summary>
    public const string NoSnapshot = "present-no-snapshot";

    /// <summary>阻断帧。</summary>
    public const string Blocked = "present-blocked";

    /// <summary>无图。</summary>
    public const string NoImage = "present-no-image";
}

/// <summary>
/// 一次呈现接管判定（纯值）：三条件 = 产图 + 卡面齐全 + 落笔同代。
/// <para><b>唯一判定点</b>：载体 Paint 回调、健康行、状态机输入都只消费本判定，
/// 不得各自用 <see cref="SurfaceFrameSnapshot.HasContent"/> 推「能不能贴」——那正是
/// 「stale 与 missing 共用通道」的成因。</para>
/// <para>条件对应关系：产图 = <see cref="SurfaceFrameSnapshot.Disposition"/> 非阻断且确有像素；
/// 卡面齐全 = <see cref="SurfaceFrameSnapshot.Completeness"/> ∈ Accepted（Full / Degraded）；
/// 落笔同代 = <see cref="SurfaceFrameSnapshot.CurrencyAgainst"/> 为 <see cref="SurfaceFrameCurrency.Same"/>。</para>
/// </summary>
/// <param name="Acceptance">裁决档。</param>
/// <param name="Currency">判定时的当期性（无图 ⇒ Absent）。</param>
/// <param name="Completeness">判定时的完整度。</param>
/// <param name="Reject">被拒原因档（Accepted/AgedReuse ⇒ None）。</param>
/// <param name="Code">原因码（证据面，不得为空）。</param>
public readonly record struct SurfacePresentVerdict(
    SurfacePresentAcceptance Acceptance,
    SurfaceFrameCurrency Currency,
    SurfaceFrameCompleteness Completeness,
    SurfacePresentReject Reject,
    string Code)
{
    /// <summary>本拍可直接贴图。</summary>
    public bool IsAccepted => Acceptance == SurfacePresentAcceptance.Accepted;

    /// <summary>本拍应贴上一张已知正确图。</summary>
    public bool IsAgedReuse => Acceptance == SurfacePresentAcceptance.AgedReuse;

    /// <summary>
    /// 本拍是否计入「交付缺失」（**帧单位**，一帧最多 +1）。
    /// <para><see cref="SurfacePresentReject.NoOpportunity"/> 不计：没给过机会不构成交付失败；
    /// <see cref="SurfaceFrameCurrency.Aged"/> 也不计（见 <see cref="IsAgedReuse"/>）。</para>
    /// </summary>
    public bool CountsAsMiss
        => Acceptance == SurfacePresentAcceptance.Rejected
           && Reject != SurfacePresentReject.NoOpportunity;

    /// <summary>没有上屏机会（唯一预置裁决）。</summary>
    public static readonly SurfacePresentVerdict NoOpportunity = new(
        SurfacePresentAcceptance.Rejected,
        SurfaceFrameCurrency.Absent,
        SurfaceFrameCompleteness.Absent,
        SurfacePresentReject.NoOpportunity,
        SurfacePresentReason.NoOpportunity);

    /// <summary>
    /// 唯一裁决入口：三条件全部成立才 <see cref="SurfacePresentAcceptance.Accepted"/>；
    /// 仅代次落后 ⇒ <see cref="SurfacePresentAcceptance.AgedReuse"/>（贴旧图、不计缺失）。
    /// </summary>
    /// <param name="snapshot">本拍快照（null = 未被生产）。</param>
    /// <param name="pinnedGeneration">落笔侧钉住的代次（当期性判据的唯一外部事实）。</param>
    /// <param name="hasOpportunity">本拍是否真的有一次可判定的上屏机会（帧/tick 级事实）。</param>
    public static SurfacePresentVerdict Evaluate(
        SurfaceFrameSnapshot? snapshot,
        long pinnedGeneration,
        bool hasOpportunity = true)
    {
        if (!hasOpportunity) return NoOpportunity;

        if (snapshot is null)
        {
            return new SurfacePresentVerdict(
                SurfacePresentAcceptance.Rejected,
                SurfaceFrameCurrency.Absent,
                SurfaceFrameCompleteness.Absent,
                SurfacePresentReject.NoSnapshot,
                SurfacePresentReason.NoSnapshot);
        }

        if (snapshot.Disposition == SurfaceFrameDisposition.Blocked)
        {
            return new SurfacePresentVerdict(
                SurfacePresentAcceptance.Rejected,
                SurfaceFrameCurrency.Absent,
                SurfaceFrameCompleteness.Absent,
                SurfacePresentReject.Blocked,
                SurfacePresentReason.Blocked);
        }

        var currency = snapshot.CurrencyAgainst(pinnedGeneration);
        if (!snapshot.HasContent || snapshot.Completeness == SurfaceFrameCompleteness.Absent)
        {
            return new SurfacePresentVerdict(
                SurfacePresentAcceptance.Rejected,
                SurfaceFrameCurrency.Absent,
                SurfaceFrameCompleteness.Absent,
                SurfacePresentReject.NoImage,
                SurfacePresentReason.NoImage);
        }

        return currency == SurfaceFrameCurrency.Aged
            ? new SurfacePresentVerdict(
                SurfacePresentAcceptance.AgedReuse,
                currency,
                snapshot.Completeness,
                SurfacePresentReject.None,
                SurfacePresentReason.Aged)
            : new SurfacePresentVerdict(
                SurfacePresentAcceptance.Accepted,
                currency,
                snapshot.Completeness,
                SurfacePresentReject.None,
                SurfacePresentReason.Accepted);
    }

    /// <summary>
    /// 裁决 → 状态机事件的**唯一映射**（宿主不得自行拼事件，否则接管判据会再次绕开三条件）。
    /// <para><see cref="SurfacePresentAcceptance.AgedReuse"/> 映射到
    /// <see cref="SurfacePresentModelEvent.AgedReused"/>：贴旧图不是「缺产出」，不得落入
    /// <see cref="SurfacePresentModelEvent.ComposeMissing"/>。</para>
    /// </summary>
    /// <param name="reentryPending">回退后连续成功帧数是否尚未达重入迟滞阈值。</param>
    public SurfacePresentModelEvent ToModelEvent(bool reentryPending = false)
        => Acceptance switch
        {
            SurfacePresentAcceptance.Accepted => reentryPending
                ? SurfacePresentModelEvent.ComposeSucceededPendingReentry
                : SurfacePresentModelEvent.ComposeSucceeded,
            SurfacePresentAcceptance.AgedReuse => SurfacePresentModelEvent.AgedReused,
            _ => SurfacePresentModelEvent.ComposeMissing,
        };
}

/// <summary>一帧的呈现效果（用于把逐控件结果上卷成帧级事实）。</summary>
public enum SurfacePresentFrameEffect
{
    /// <summary>本帧不改变任何计量（如没有上屏机会：两轴都不动）。</summary>
    None = 0,

    /// <summary>本帧接管成功。</summary>
    Accepted = 1,

    /// <summary>本帧贴旧图（不计缺失、不复位模型）。</summary>
    AgedReuse = 2,

    /// <summary>本帧计一次交付缺失（**至多 +1**，与控件数无关）。</summary>
    Missed = 3,
}

/// <summary>一帧上屏机会的结算结果（帧单位事实；下游只读这一条，不逐控件读）。</summary>
/// <param name="FrameOrdinal">帧序号（每开一帧 +1）。</param>
/// <param name="Generation">本帧所用快照代次。</param>
/// <param name="Verdict">接管裁决。</param>
/// <param name="ControlMisses">本帧内上报失败的控件次数（<b>只作诊断</b>，不影响缺失计量）。</param>
/// <param name="Effect">本帧对计量轴的作用。</param>
/// <param name="MissStreakFrames">结算后的连续缺失帧数。</param>
/// <param name="SuccessStreakFrames">结算后的连续接管帧数。</param>
public readonly record struct SurfacePresentFrameResult(
    long FrameOrdinal,
    long Generation,
    SurfacePresentVerdict Verdict,
    int ControlMisses,
    SurfacePresentFrameEffect Effect,
    int MissStreakFrames,
    int SuccessStreakFrames);

/// <summary>
/// 一次「上屏机会」的票据：一帧开一张，逐控件结果只上卷到本票，帧末结算一次。
/// <para><b>为什么必须按帧</b>：旧计量按控件落笔次数计，一帧内 N 个控件失败即 miss +N，
/// 3 个控件失败就够「满 3」而误退呈现模型。帧单位下无论多少控件失败，本帧最多 +1。</para>
/// </summary>
public sealed class SurfacePresentFrame
{
    private readonly SurfacePresentMeter _meter;
    private readonly long _ordinal;
    private readonly long _generation;
    private int _controlMisses;
    private volatile bool _closed;

    internal SurfacePresentFrame(SurfacePresentMeter meter, long ordinal, long generation)
    {
        _meter = meter;
        _ordinal = ordinal;
        _generation = generation;
    }

    /// <summary>本帧所用快照代次。</summary>
    public long Generation => _generation;

    /// <summary>本帧已上报失败的控件次数（诊断用；不影响缺失计量）。</summary>
    public int ControlMisses => Volatile.Read(ref _controlMisses);

    /// <summary>上报一次控件级失败（**只计数，不推进任何计量轴**）。</summary>
    public void ReportControlMiss()
    {
        if (_closed) return;
        Interlocked.Increment(ref _controlMisses);
    }

    /// <summary>帧末结算（每票仅一次；重复结算视为调用方缺陷）。</summary>
    /// <param name="verdict">本帧接管裁决。</param>
    public SurfacePresentFrameResult Complete(in SurfacePresentVerdict verdict)
    {
        if (_closed)
        {
            throw new InvalidOperationException(
                "surface-present-frame-already-closed: 一帧只能结算一次（重复结算会把同一交付计两次）");
        }

        _closed = true;
        return _meter.Complete(_ordinal, _generation, verdict, ControlMisses);
    }
}

/// <summary>停滞判定的轴（超时与计数是两条轴，**原因码不得共用**）。</summary>
public enum SurfacePresentStall
{
    /// <summary>未停滞。</summary>
    None = 0,

    /// <summary>时间轴：距上次接管成功超过停滞时限。</summary>
    TimeStall = 1,

    /// <summary>计数轴：已接管后连续多帧交付缺失。</summary>
    DeliveryMiss = 2,
}

/// <summary>停滞判定结果（同时给出状态机事件与原因码，保证两轴不串码）。</summary>
/// <param name="Kind">停滞轴。</param>
/// <param name="Event">应送入状态机的事件（未停滞 ⇒ 默认值，不参与迁移）。</param>
/// <param name="Code">原因码（未停滞 ⇒ 空）。</param>
public readonly record struct SurfacePresentStallDecision(
    SurfacePresentStall Kind,
    SurfacePresentModelEvent Event,
    string Code)
{
    /// <summary>未停滞。</summary>
    public static readonly SurfacePresentStallDecision None = new(
        SurfacePresentStall.None, default, string.Empty);

    /// <summary>是否停滞。</summary>
    public bool IsStalled => Kind != SurfacePresentStall.None;
}

/// <summary>
/// 逐窗口的呈现计量（**计量单位 = 帧**，不是控件落笔次数）：
/// 连续缺失帧数 / 连续接管帧数 / 上次接管时刻，以及两轴停滞的唯一判定。
/// <para>线程归属：帧票在呈现线程创建与结算，健康面在任意线程只读；读写经同一把锁，
/// 因此不依赖线程静态字段（旧实现的「跨线程各读各的空账」即由此而来）。</para>
/// </summary>
public sealed class SurfacePresentMeter
{
    private readonly object _gate = new();
    private long _frameOrdinal;
    private int _missStreakFrames;
    private int _successStreakFrames;
    private long _lastAcceptedMs;

    /// <summary>连续缺失帧数（<see cref="SurfaceFrameCurrency.Aged"/> 不计）。</summary>
    public int MissStreakFrames
    {
        get
        {
            lock (_gate) return _missStreakFrames;
        }
    }

    /// <summary>连续接管帧数（重入迟滞的判据）。</summary>
    public int SuccessStreakFrames
    {
        get
        {
            lock (_gate) return _successStreakFrames;
        }
    }

    /// <summary>最近一次接管成功的墙钟（毫秒；0 = 尚未接管过）。</summary>
    public long LastAcceptedMs
    {
        get
        {
            lock (_gate) return _lastAcceptedMs;
        }
    }

    /// <summary>开一帧上屏机会（返回的票由调用方在帧末结算一次）。</summary>
    /// <param name="generation">本帧所用快照代次。</param>
    public SurfacePresentFrame BeginFrame(long generation)
        => new(this, Interlocked.Increment(ref _frameOrdinal), generation);

    /// <summary>两轴停滞判定（唯一实现）：先判计数轴，再判时间轴，各自给出独立原因码。</summary>
    /// <param name="nowMs">当前墙钟（毫秒）。</param>
    public SurfacePresentStallDecision ClassifyStall(long nowMs)
    {
        lock (_gate)
        {
            if (_missStreakFrames >= SurfacePresentModelMachine.DeliveryMissStreakLimit)
            {
                return new SurfacePresentStallDecision(
                    SurfacePresentStall.DeliveryMiss,
                    SurfacePresentModelEvent.DeliveryMissed,
                    SurfacePresentModelMachine.CodeDeliveryMiss);
            }

            if (_lastAcceptedMs != 0 && nowMs - _lastAcceptedMs >= SurfacePresentModelMachine.StallTimeoutMs)
            {
                return new SurfacePresentStallDecision(
                    SurfacePresentStall.TimeStall,
                    SurfacePresentModelEvent.Stalled,
                    SurfacePresentModelMachine.CodeTimeStall);
            }

            return SurfacePresentStallDecision.None;
        }
    }

    /// <summary>复位（卸载/测试）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _missStreakFrames = 0;
            _successStreakFrames = 0;
            _lastAcceptedMs = 0;
        }

        Interlocked.Exchange(ref _frameOrdinal, 0);
    }

    internal SurfacePresentFrameResult Complete(
        long ordinal, long generation, in SurfacePresentVerdict verdict, int controlMisses)
    {
        lock (_gate)
        {
            SurfacePresentFrameEffect effect;
            switch (verdict.Acceptance)
            {
                case SurfacePresentAcceptance.Accepted:
                    _missStreakFrames = 0;
                    _successStreakFrames++;
                    _lastAcceptedMs = Environment.TickCount64;
                    effect = SurfacePresentFrameEffect.Accepted;
                    break;

                case SurfacePresentAcceptance.AgedReuse:
                    // 贴旧图既不是新成功，也不是缺失：两条轴都不动（07 F3）。
                    effect = SurfacePresentFrameEffect.AgedReuse;
                    break;

                default:
                    if (verdict.CountsAsMiss)
                    {
                        _missStreakFrames++;
                        _successStreakFrames = 0;
                        effect = SurfacePresentFrameEffect.Missed;
                    }
                    else
                    {
                        // 没机会：不构成交付失败，两轴都不动。
                        effect = SurfacePresentFrameEffect.None;
                    }

                    break;
            }

            return new SurfacePresentFrameResult(
                ordinal,
                generation,
                verdict,
                controlMisses,
                effect,
                _missStreakFrames,
                _successStreakFrames);
        }
    }
}
