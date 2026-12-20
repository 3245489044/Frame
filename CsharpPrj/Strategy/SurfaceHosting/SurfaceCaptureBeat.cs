#nullable enable

using System;
using System.Globalization;
using System.Threading;
using ContractFramework.Observability;
using ContractFramework.Runtime;
using Modules.Hardware.Scheduling;
using Modules.Threading;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Compat;
using Strategy.SurfaceHosting.Evidence;
using Strategy.SurfaceHosting.Present;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 采集拍（层 3）：一次采集尝试的**唯一结算点**——完成 / 沿用 / 放弃三种结论，
/// 以及计数、连续段、健康面、证据事实都在这里决定。
/// <para>WinForms 能力（InvokeRequired / BeginInvoke / EndInvoke / 控件采集）经 <see cref="ISurfaceCapturePort"/>
/// 注入；本类不引用任何 <c>Form/Control/Timer</c>，也不持有窗口生命周期。</para>
/// </summary>
public sealed class SurfaceCaptureBeat
{
    /// <summary>载体能力端口（唯一实现留在 WinForms 适配层；实现只转发，不加业务判定）。</summary>
    public interface ISurfaceCapturePort
    {
        /// <summary>窗体条件给出的缺席（WindowDisposed 的唯一产出实现）；null = 可继续。</summary>
        SurfaceCaptureAbsence? WindowAbsence { get; }

        /// <summary>本拍是否需要跨线程封送（宿主 <c>InvokeRequired</c>）。</summary>
        bool RequireMarshal { get; }

        IAsyncResult BeginInvokeOnUi(Action action);

        void EndInvokeOnUi(IAsyncResult ar);

        /// <summary>开始本次采集通道（清空卡片级派生投影，按需标全量）。</summary>
        void BeginCapturePass();

        bool CanSkip { get; }

        int DirtyCount { get; }

        bool IsFull { get; }

        int LastComputed { get; }

        /// <summary>在 UI 线程执行一次采集体（返回完整尝试结果）。</summary>
        SurfaceCaptureAttempt CaptureOnUi();

        /// <summary>账本里上一拍的可用输入（无 ⇒ null）。</summary>
        SurfaceFrameInput? LastUsableInput { get; }

        /// <summary>沿用拍：只换指针与背板事实，不重算任何几何。</summary>
        SurfaceFrameInput ReuseWithLiveFacts(SurfaceFrameInput reusable);

        /// <summary>
        /// 沿用拍前复核：背板事实是否需要重采（页场从缺席/平坦变为可用时不得继续沿用旧背板结论）。
        /// <para>由载体只读当前背板与页场状态给出；true ⇒ 本拍跳过零封送快路径，走完整采集重建背板。</para>
        /// </summary>
        bool ReuseNeedsBackdropRefresh(SurfaceFrameInput reusable);

        long BackdropAgeMs { get; }

        PresentFacts? Present { get; }

        long PaintedGenerationCount { get; }

        long MixedGenerationFrameCount { get; }

        long OrderMismatchFrameCount { get; }

        int? LastPaintedOverlapPairs { get; }
    }

    /// <summary>采集封送上界（唯一声明）。</summary>
    public const int CaptureMarshalTimeoutMs = 2000;

    private const int CaptureTimeoutStreakLimit = 3;

    private static readonly WaitBound CaptureMarshalBound =
        WaitBound.Bounded("surface.capture.marshal.timing", CaptureMarshalTimeoutMs);

    private readonly WindowEvidenceEmitter _evidence;
    private readonly string _windowId;
    private readonly SurfaceFrameRefreshRenderer _renderer;
    private readonly ISurfaceCapturePort _port;

    private readonly EvidenceDeclaration _captureMarshalEvidence;
    private readonly EvidenceDeclaration _backdropEvidence;
    private readonly EvidenceDeclaration _captureTimeoutEvidence;
    private readonly EvidenceDeclaration _sourceInactiveEvidence;

    private static long _captureMarshals;
    private static long _captureMarshalAttempts;
    private static long _captureTimeouts;
    private static long _captureCount;
    private static long _captureSkips;
    private static long _captureDirtyControls;
    private static long _captureComputedControls;

    public static long CaptureMarshalCount => Interlocked.Read(ref _captureMarshals);
    public static long CaptureMarshalAttemptCount => Interlocked.Read(ref _captureMarshalAttempts);
    public static long CaptureTimeoutCount => Interlocked.Read(ref _captureTimeouts);
    public static long CaptureCount => Interlocked.Read(ref _captureCount);
    public static long CaptureSkipCount => Interlocked.Read(ref _captureSkips);
    public static long CaptureDirtyControlCount => Interlocked.Read(ref _captureDirtyControls);
    public static long CaptureComputedControlCount => Interlocked.Read(ref _captureComputedControls);

    /// <summary>清零采集封送判据计数（不影响任何运行状态）。</summary>
    public static void ResetCounters()
    {
        Interlocked.Exchange(ref _captureMarshals, 0);
        Interlocked.Exchange(ref _captureMarshalAttempts, 0);
        Interlocked.Exchange(ref _captureTimeouts, 0);
        Interlocked.Exchange(ref _captureCount, 0);
        Interlocked.Exchange(ref _captureSkips, 0);
        Interlocked.Exchange(ref _captureDirtyControls, 0);
        Interlocked.Exchange(ref _captureComputedControls, 0);
    }

    /// <summary>本拍封送计时（唯一写入点 = 本类；唯一读取点 = 证据写手）。</summary>
    public CaptureMarshalSample TickMarshal { get; private set; } = CaptureMarshalSample.NotMarshaled;

    /// <summary>本拍采集侧卡数（null = 本拍没有采集成功，**不是 0 张卡**）。</summary>
    public int? TickCapturedCards { get; private set; }

    private int _captureTimeoutStreak;
    private int _frameSourceInactiveReported;
    private long _captureSequence;

    public SurfaceCaptureBeat(
        string windowId,
        WindowEvidenceEmitter evidence,
        SurfaceFrameRefreshRenderer renderer,
        ISurfaceCapturePort port)
    {
        _windowId = windowId;
        _evidence = evidence;
        _renderer = renderer;
        _port = port;
        _captureMarshalEvidence = _evidence.Declare("surface.capture.marshal.timing", GateKind.Conditional);
        _backdropEvidence = _evidence.Declare("surface.backdrop.sample", GateKind.Conditional);
        _captureTimeoutEvidence = _evidence.Declare("surface.capture.marshal_timeout.queue", GateKind.Conditional);
        _sourceInactiveEvidence = _evidence.Declare("surface.capture.source_inactive", GateKind.Conditional);
    }

    /// <summary>每拍复位本拍事实：本拍没发生的事情不得沿用上一拍的值。</summary>
    public void ResetBeat()
    {
        TickMarshal = CaptureMarshalSample.NotMarshaled;
        TickCapturedCards = null;
    }

    /// <summary>
    /// 本拍采集（UI 线程封送）：返回一次尝试的完整结果（输入，或一个显式缺席原因）。
    /// </summary>
    public SurfaceCaptureAttempt CaptureInput()
    {
        if (_port.WindowAbsence is { } windowAbsence)
        {
            return SurfaceCaptureAttempt.Missing(windowAbsence);
        }

        _port.BeginCapturePass();

        // 零封送快路径：无脏控件 + 无全量失效 + 账本里已有可用输入 + 背板无需复核 ⇒ 沿用上一拍卡片。
        if (_port.CanSkip && _port.LastUsableInput is { } reusable
            && !_port.ReuseNeedsBackdropRefresh(reusable))
        {
            Interlocked.Increment(ref _captureSkips);
            var reused = _port.ReuseWithLiveFacts(reusable);
            TickCapturedCards = reused.Cards.Count;
            var settledReuse = Settle(CaptureSettleFact.Reused(reused));

            var backdrop = reused.Backdrop;
            var backdropState = backdrop is { Available: true } ? "sampled" : "emulated";
            var backdropVersion = backdrop is null
                ? UnknownTokens.Dash
                : backdrop.Version.ToString(CultureInfo.InvariantCulture);
            if (SurfaceLogEmission.ShouldEmitChanged(
                    "surface.capture.marshal.timing",
                    WindowIdOf(),
                    "reused|" + backdropState + "|" + backdropVersion,
                    SurfaceLogEmission.CaptureWaitMs))
            {
                EmitCaptureEvidence("reused", marshaled: false, dirty: 0, computed: 0, reused,
                    queueMs: null, execMs: null, roundTripMs: null);
            }

            return settledReuse;
        }

        var dirty = _port.DirtyCount;
        var full = _port.IsFull;
        var attempt = SurfaceCaptureAttempt.None;
        var queueMs = 0.0;
        var execMs = 0.0;

        var marshaled = _port.RequireMarshal;
        var blockedStartedTick = Environment.TickCount64;

        void Capture() => attempt = _port.CaptureOnUi();

        if (marshaled)
        {
            var captureId = $"{WindowIdOf()}:{Interlocked.Increment(ref _captureSequence):D6}";
            string? abandonedReason = null;
            var marshal = BoundMarshalProtocol.Run(
                action => _port.BeginInvokeOnUi(action),
                handle => _port.EndInvokeOnUi(handle),
                Capture,
                CaptureMarshalBound,
                reason => abandonedReason = reason);

            if (marshal.Kind == MarshalOutcomeKind.Abandoned)
            {
                return Settle(CaptureSettleFact.AbandonedBy(
                    marshal.Detail ?? abandonedReason ?? marshal.AbandonReason ?? "abandoned",
                    marshal.WorkStarted,
                    Environment.TickCount64 - blockedStartedTick,
                    dirty,
                    full,
                    marshal.AbandonReason ?? "abandoned",
                    captureId));
            }

            queueMs = marshal.WaitMs;
            execMs = marshal.ExecMs;
        }
        else
        {
            Capture();
        }

        var roundTripMs = Environment.TickCount64 - blockedStartedTick;

        var computed = _port.LastComputed;
        var captured = attempt.Input;
        TickCapturedCards = captured?.Cards.Count;
        Interlocked.Increment(ref _captureCount);
        Interlocked.Add(ref _captureDirtyControls, dirty);
        Interlocked.Add(ref _captureComputedControls, computed);

        var settled = Settle(CaptureSettleFact.Completed(attempt, marshaled, queueMs, execMs, roundTripMs));

        EmitCaptureEvidence(
            full ? "full" : "delta",
            marshaled,
            dirty,
            computed,
            captured,
            marshaled ? queueMs : 0d,
            marshaled ? execMs : 0d,
            roundTripMs);

        return settled;
    }

    private string WindowIdOf() => _windowId;

    private SurfaceCaptureAttempt Settle(CaptureSettleFact fact)
    {
        if (fact.Marshaled) Interlocked.Increment(ref _captureMarshalAttempts);
        // BlockedMs 是实测墙钟（排队 + 执行），成功/放弃同义；健康失败只在 Abandoned 分支记。
        if (fact.BlockedMs > 0) _renderer.ReportCaptureBlocked(fact.BlockedMs);

        if (fact.Settlement == CaptureSettlement.Completed)
        {
            if (fact.Marshaled) Interlocked.Increment(ref _captureMarshals);
            TickMarshal = fact.Marshaled
                ? new CaptureMarshalSample(Abandoned: false, QueueMs: fact.QueueMs, ExecMs: fact.ExecMs)
                : CaptureMarshalSample.NotMarshaled;
            SurfaceFrameHealth.ClearBlocked();
            _captureTimeoutStreak = 0;
            Interlocked.Exchange(ref _frameSourceInactiveReported, 0);
            return fact.Attempt;
        }

        if (fact.Settlement == CaptureSettlement.Reused)
        {
            TickMarshal = CaptureMarshalSample.NotMarshaled;
            SurfaceFrameHealth.ClearBlocked();
            _captureTimeoutStreak = 0;
            Interlocked.Exchange(ref _frameSourceInactiveReported, 0);
            return fact.Attempt;
        }

        Interlocked.Increment(ref _captureTimeouts);
        TickMarshal = new CaptureMarshalSample(Abandoned: true, QueueMs: null, ExecMs: null);
        SurfaceFrameHealth.RecordBlocked(fact.AbandonedReason!);

        var streak = ++_captureTimeoutStreak;
        _evidence.Emit(_captureTimeoutEvidence, _ => new
        {
            window = WindowIdOf(),
            queueMs = (object?)null,
            timeoutMs = CaptureMarshalTimeoutMs,
            dirty = fact.Dirty,
            full = fact.Full,
            blocked = fact.AbandonedReason,
            reason = fact.AbandonKind,
            captureId = fact.CaptureId,
            workStarted = fact.WorkStarted,
            streak,
        });

        if (streak >= CaptureTimeoutStreakLimit
            && Interlocked.Exchange(ref _frameSourceInactiveReported, 1) == 0)
        {
            JudgmentHub.Publish(JudgmentFact.Fail(
                "frame", "capture", "frame-source-inactive",
                $"连续 {streak} 拍采集封送超时（timeoutMs={CaptureMarshalTimeoutMs}）：帧源判定失活",
                JudgmentCounts.Of(("streak", streak), ("timeouts", (int)CaptureTimeoutCount))));
            _evidence.Emit(_sourceInactiveEvidence, _ => new
            {
                window = WindowIdOf(),
                streak,
                timeoutMs = CaptureMarshalTimeoutMs,
                timeouts = CaptureTimeoutCount,
            });
        }

        return SurfaceCaptureAttempt.Missing(SurfaceCaptureAbsence.MarshalTimeout);
    }

    /// <summary>采集/沿用的证据行（封送分账 + 背板来源，同一拍成对出现）。</summary>
    private void EmitCaptureEvidence(
        string kind,
        bool marshaled,
        int dirty,
        int computed,
        SurfaceFrameInput? input,
        double? queueMs,
        double? execMs,
        double? roundTripMs)
    {
        var present = _port.Present;

        _evidence.Emit(_captureMarshalEvidence, _ => new
        {
            window = WindowIdOf(),
            kind,
            marshaled,
            dirty,
            computed,
            cards = SurfaceFrameEvidenceWriter.Measurement(TickCapturedCards),
            queueMs = SurfaceFrameEvidenceWriter.Milliseconds(queueMs),
            execMs = SurfaceFrameEvidenceWriter.Milliseconds(execMs),
            roundTripMs = SurfaceFrameEvidenceWriter.Milliseconds(roundTripMs),
            paintedGenerations = _port.PaintedGenerationCount,
            mixedGenerationFrames = _port.MixedGenerationFrameCount,
            orderedDraws = CounterText(present, x => x.OrderedDraws),
            unorderedDraws = CounterText(present, x => x.UnorderedDraws),
            orderMismatchFrames = _port.OrderMismatchFrameCount,
            paintedOverlapPairs = _port.LastPaintedOverlapPairs is { } overlapPairs
                ? (object)overlapPairs
                : UnknownTokens.Dash,
            cardBlits = CounterText(present, x => x.CardBlits),
            captureSkips = CounterText(present, x => x.CaptureSkips),
            evalRuns = CounterText(present, x => x.EvalRuns),
            evalTiles = CounterText(present, x => x.EvalTiles),
            evalFailures = CounterText(present, x => x.EvalFailures),
        });

        _evidence.Emit(_backdropEvidence, _ => new
        {
            window = WindowIdOf(),
            backdropSampled = input?.Backdrop is { Available: true },
            backdropEmulated = input?.Backdrop is not { Available: true },
            backdropVersion = input?.Backdrop is { } backdrop ? (object)backdrop.Version : UnknownTokens.Dash,
            backdropSource = input?.Backdrop?.Detail is { Length: > 0 } detail ? detail : UnknownTokens.Dash,
            backdropAgeMs = _port.BackdropAgeMs,
        });
    }

    private static string? CounterText(PresentFacts? facts, Func<PresentFacts, long> pick)
        => facts is { } known ? pick(known).ToString(CultureInfo.InvariantCulture) : null;
}

/// <summary>本拍封送计时（排队 / 执行只在成功封送时存在；放弃拍两段不可分离 ⇒ null）。</summary>
public readonly record struct CaptureMarshalSample(bool Abandoned, double? QueueMs, double? ExecMs)
{
    public static readonly CaptureMarshalSample NotMarshaled = new(false, null, null);
}

/// <summary>本拍采集结算的三种结论（封闭，不扩展成第四态）。</summary>
public enum CaptureSettlement
{
    /// <summary>本拍拿到了执行权并走完了采集（结果可能是输入，也可能是显式缺席）。</summary>
    Completed = 0,

    /// <summary>本拍没有发起采集，沿用账本里上一拍可用输入（**不是缺席**）。</summary>
    Reused,

    /// <summary>封送在途超过上界，本拍放弃（迟到结果被协议丢弃）。</summary>
    Abandoned,
}

/// <summary>本拍采集的结算事实（调用方只交事实，不交口径）。</summary>
public readonly record struct CaptureSettleFact(
    CaptureSettlement Settlement,
    SurfaceCaptureAttempt Attempt,
    string? AbandonedReason,
    bool WorkStarted,
    bool Marshaled,
    double QueueMs,
    double ExecMs,
    double BlockedMs,
    int Dirty,
    bool Full,
    string? AbandonKind = null,
    string? CaptureId = null)
{
    internal static CaptureSettleFact Completed(
        SurfaceCaptureAttempt attempt, bool marshaled, double queueMs, double execMs, double blockedMs)
        => new(CaptureSettlement.Completed, attempt, null, false, marshaled, queueMs, execMs, blockedMs, 0, false);

    internal static CaptureSettleFact Reused(SurfaceFrameInput input)
        => new(CaptureSettlement.Reused, SurfaceCaptureAttempt.Reused(input), null, false, false, 0, 0, 0, 0, false);

    internal static CaptureSettleFact AbandonedBy(
        string reason, bool workStarted, double blockedMs, int dirty, bool full,
        string abandonKind, string captureId)
        => new(CaptureSettlement.Abandoned, SurfaceCaptureAttempt.None, reason, workStarted, true, 0, 0, blockedMs, dirty, full,
            abandonKind, captureId);
}
