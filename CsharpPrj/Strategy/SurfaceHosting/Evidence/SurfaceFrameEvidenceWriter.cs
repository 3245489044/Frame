#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using ContractFramework.Observability;
using Modules.Hardware.Scheduling;
using Share.SurfacePaint.Compat;
using Strategy.Refresh.Model;
using Strategy.SurfaceHosting.Metrics;
using Strategy.SurfaceHosting.Present;

namespace Strategy.SurfaceHosting.Evidence;

/// <summary>
/// 每拍证据写手（层 3）：把「本拍事实」投影为已发布模板的证据行。
/// <para>为什么外提到本层：这些行只消费 <see cref="RefreshCycleResult"/> / <see cref="FrameBeatReport"/> /
/// 渲染器读数与本窗计数，不含任何 <c>Form/Control/Timer</c> 能力；留在宿主会把「日志投影」和
/// 「窗口装配」写成同一份职责。</para>
/// <para>契约：msgId、字段名、字段集合、占位词 <see cref="UnknownTokens.Dash"/> 的缺值语义逐字不变；
/// 本类不重算契约结论，也不新开第二个计数账本。</para>
/// </summary>
public sealed class SurfaceFrameEvidenceWriter
{
    private readonly string _windowId;
    private readonly WindowEvidenceEmitter _evidence;
    private readonly IEvidenceSink _sink;
    private readonly SurfaceFrameRefreshRenderer _renderer;
    private readonly Func<long> _globalSuppressed;

    private readonly EvidenceDeclaration _timingEvidence;
    private readonly EvidenceDeclaration _healthEvidence;
    private readonly EvidenceDeclaration _phaseEvidence;
    private readonly EvidenceDeclaration _captureWaitEvidence;
    private readonly EvidenceDeclaration _composeThreadEvidence;
    private readonly EvidenceDeclaration _pointerCoalesceEvidence;

    /// <summary>本拍脏源标签（**只进日志**：不参与取数过滤，也不再作为调度器的 scope 键）。</summary>
    private string _dirtyReason = "full";

    /// <summary>指针命中集「拿不到几何」的唯一编码（没有快照/没有卡）；与命中 0 张卡语义不同。</summary>
    private const int PointerGeometryUnknown = -1;

    private int _lastPointerHitCards = PointerGeometryUnknown;
    private int _lastPointerDirtyCards = PointerGeometryUnknown;

    // 逐帧增量基线：上一次**已落盘** timing 行时的累计值（累计值直接进逐帧行会把空拍读成「本帧也发布了 N 次」）。
    private long _lastEmittedPointerPublishes;
    private long _lastEmittedLateDelivered;
    private long _lastEmittedLateDropped;

    /// <summary>上次发布折叠账的 tick（<see cref="EmitCollapseAccount"/> 的窗口起点）。</summary>
    private long _lastCollapseAccountMs;

    /// <summary>显示层折叠账的 source（与闸的窗口抑制分开归因；数字 = LogCollapser 实际丢弃条数）。</summary>
    private const string CollapseAccountSource = "surface.log.collapser";

    /// <summary>UI 线程真实 id（由载体在其 Attach 时写入；本类只读）。</summary>
    public int UiThreadId { get; set; }

    public SurfaceFrameEvidenceWriter(
        string windowId,
        WindowEvidenceEmitter evidence,
        IEvidenceSink sink,
        SurfaceFrameRefreshRenderer renderer,
        Func<long> globalSuppressed)
    {
        _windowId = windowId;
        _evidence = evidence;
        _sink = sink;
        _renderer = renderer;
        _globalSuppressed = globalSuppressed;
        _lastCollapseAccountMs = Environment.TickCount64;

        _timingEvidence = _evidence.Declare(SurfaceLogEmission.FrameTimingKey, GateKind.Changed);
        _healthEvidence = _evidence.Declare(SurfaceLogEmission.HealthKey, GateKind.Conclusion);
        _phaseEvidence = _evidence.Declare(SurfaceLogEmission.PhaseAccountKey, GateKind.Conclusion);
        _captureWaitEvidence = _evidence.Declare(SurfaceLogEmission.CaptureWaitKey, GateKind.Windowed);
        _composeThreadEvidence = _evidence.Declare(SurfaceLogEmission.ComposeThreadKey, GateKind.Shape);
        _pointerCoalesceEvidence = _evidence.Declare(SurfaceLogEmission.PointerCoalesceKey, GateKind.Conditional);
    }

    /// <summary>本拍脏源（宿主标脏写点同步到这里；读数只进日志）。</summary>
    public string DirtyReason => Volatile.Read(ref _dirtyReason) ?? "full";

    /// <summary>记录本拍脏源标签（唯一写点 = 宿主的窗口级标脏入口）。</summary>
    public void NoteDirty(string reason) => Volatile.Write(ref _dirtyReason, reason);

    /// <summary>记录指针命中几何（唯一写点 = 宿主的指针发布出口）。</summary>
    public void NotePointerHits(int hitCards, int dirtyCards)
    {
        _lastPointerHitCards = hitCards;
        _lastPointerDirtyCards = dirtyCards;
    }

    /// <summary>
    /// 增量基线随窗口建立：PointerPublishCount 是进程级累加，若基线留 0，新窗口首帧会把上一窗口的
    /// 全部发布量记成本帧增量。renderer 是逐宿主实例，其余两个基线取它的初值（通常为 0）。
    /// </summary>
    public void ResetDeltas()
    {
        _lastEmittedPointerPublishes = PointerPublishCountSource?.Invoke() ?? 0;
        _lastEmittedLateDelivered = _renderer.LateDelivered;
        _lastEmittedLateDropped = _renderer.LateDroppedByCap;
    }

    /// <summary>宿主注入的进程级指针发布计数（唯一事实源仍在宿主静态计数器）。</summary>
    public Func<long>? PointerPublishCountSource { get; set; }

    /// <summary>
    /// 每拍证据（同一次限频判定、同一份契约结论）。
    /// <para><c>frame.pipeline.timing</c> 与 <c>frame.pipeline.health</c> 同源同拍：本拍全部字段由
    /// <see cref="RefreshCycleResult"/> / <see cref="FrameBeatReport"/> 一次取齐。</para>
    /// </summary>
    public void EmitCycle(
        RefreshCycleResult result,
        FrameIdentity identity,
        long cycleStarted,
        bool rendered,
        bool gatherLate,
        SurfaceFrameEvidenceFacts facts)
    {
        var renderer = _renderer;
        var timing = SurfaceFrameTiming.Enabled;
        var trigger = DescribeTrigger(result.Trigger, result.Outcome);
        // 闸的形状只吃**结构标签**（脏源类别 + 车道），不吃 #hits/#dirty 计数。
        var triggerKind = DescribeTriggerKind(result.Trigger);
        var outcome = OutcomeCode(result.Outcome);
        // 「本拍合成过」的唯一编码是渲染器的 LastComposedThisBeat（逐拍复位；判据不得读 LastGeneration）。
        var composeRan = rendered && renderer.LastComposedThisBeat;
        var state = string.Join(
            "|",
            outcome,
            triggerKind,
            result.Delivered ? "1" : "0",
            composeRan ? "1" : "0");

        _evidence.EmitShapeRows(_timingEvidence, state, emptySuppressed =>
        {
            // 指针事件合并的计数是事件级的，不是日志抑制：由独立 Debug 键承载。
            var pointerSuppressed = SurfaceLogEmission.ConsumePointerSuppressed(_windowId);
            if (pointerSuppressed > 0)
            {
                _evidence.Emit(_pointerCoalesceEvidence, _ => new
                {
                    window = _windowId,
                    dropped = pointerSuppressed,
                    windowMs = SurfaceLogEmission.PointerCoalesceMs,
                });
            }

            // 帧周期只测一次：timing 与 health 同源取同一值。
            var cycleMs = Math.Round(SurfaceFrameTiming.ElapsedMs(cycleStarted), 2);
            var deliverMs = result.Delivered && facts.LastDeliverMs is { } delivered
                ? (double?)Math.Round(delivered, 2)
                : null;
            var report = FrameBeatReport.Create(
                identity,
                outcome,
                result.Delivered,
                trigger,
                cycleMs,
                rendered,
                composeRan,
                gatherLate,
                rendered ? renderer.LastGatherMs : null,
                rendered ? renderer.LastComposeMs : null,
                rendered ? renderer.LastEmitMs : null,
                deliverMs,
                rendered ? renderer.LastCards : null,
                gatherLate ? renderer.LastGatherOverrunMs : null,
                string.IsNullOrEmpty(result.Fingerprint) ? UnknownTokens.Dash : result.Fingerprint!,
                result.Failure?.Kind ?? UnknownTokens.Dash,
                result.Failure?.Detail is { Length: > 0 } failureDetail ? failureDetail : UnknownTokens.Dash,
                facts.TickCapturedCards,
                emptySuppressed);

            if (timing)
            {
                EmitCycleTimingRow(report);
            }

            if (ShouldEmitHealthRow(result, gatherLate))
                EmitCycleHealthRow(report, triggerKind, composeRan, facts);
        });
    }

    /// <summary>健康行只在**结论异常**时落盘：失败/阻塞拍、或本拍迟到聚拢。</summary>
    private static bool ShouldEmitHealthRow(RefreshCycleResult result, bool gatherLate)
        => gatherLate
           || result.Failure is not null
           || result.Outcome is RefreshOutcome.Failed or RefreshOutcome.Blocked;

    /// <summary>分段耗时行（模板已发布：占位符集合不可增删；新增字段一律新开 msgId）。</summary>
    private void EmitCycleTimingRow(FrameBeatReport report)
    {
        // 本行由**已放行的形状闸**内部直接写盘：外层 EmitShapeRows 已完成限频判定，
        // 再走 Emit（Changed 类别无形状签名）会触发 evidence-shape-required。
        _sink.Write(SurfaceLogEmission.FrameTimingKey, new
        {
            window = _windowId,
            frame = Measurement(report.Identity.Frame),
            produced = report.Produced,
            trigger = report.Trigger,
            gatherMs = report.Milliseconds(report.GatherMs),
            composeMs = report.Milliseconds(report.ComposeMs),
            emitMs = report.Milliseconds(report.EmitMs),
            deliverMs = report.Milliseconds(report.DeliverMs),
            cycleMs = report.CycleMs,
            cards = report.CardCount(),
            pointerPublishesDelta = TakeDelta(
                PointerPublishCountSource?.Invoke() ?? _lastEmittedPointerPublishes,
                ref _lastEmittedPointerPublishes),
            lateDeliveredDelta = TakeDelta(_renderer.LateDelivered, ref _lastEmittedLateDelivered),
            lateDroppedDelta = TakeDelta(_renderer.LateDroppedByCap, ref _lastEmittedLateDropped),
            emptySuppressed = report.EmptySuppressed,
        });
    }

    /// <summary>每拍健康行（<c>frame.pipeline.health</c>）：只投影契约结果与本拍实测事实。</summary>
    private void EmitCycleHealthRow(
        FrameBeatReport report, string triggerKind, bool composeRan, SurfaceFrameEvidenceFacts facts)
    {
        var present = facts.Present;
        var conclusion = string.Join(
            "|",
            report.Outcome,
            triggerKind,
            report.Failure,
            report.Delivered ? "1" : "0",
            composeRan ? "1" : "0");

        _evidence.EmitConclusion(_healthEvidence, conclusion, _ => new
        {
            window = _windowId,
            outcome = report.Outcome,
            produced = report.Produced,
            frameDispatched = report.Delivered,
            trigger = report.Trigger,
            durationMs = report.CycleMs,
            fingerprint = report.Fingerprint,
            failure = report.Failure,
            failureDetail = report.FailureDetail,
            gatherLate = report.GatherLate,
            gatherOverrunMs = report.GatherLate && report.GatherOverrunMs is { } overrun
                ? (object)Math.Round(overrun, 2)
                : UnknownTokens.Dash,
            lateGatherBeats = report.FrameScoped(facts.LateGatherBeats),
            lateGatherDelivered = report.FrameScoped(facts.LateGatherDelivered),
            framePresented = CounterText(present, x => x.Delivered),
            presentRequests = CounterText(present, x => x.PresentRequests),
            composedPresents = CounterText(present, x => x.ComposedPresents),
            emptyNoHost = CounterText(present, x => x.Ledger.EmptyNoHost),
            emptyNoSnapshot = CounterText(present, x => x.Ledger.EmptyNoSnapshot),
            emptyNoContent = CounterText(present, x => x.Ledger.EmptyNoContent),
            emptyGeometryMismatch = CounterText(present, x => x.Ledger.EmptyGeometryMismatch),
            emptyNoClient = CounterText(present, x => x.Ledger.EmptyNoClient),
            capturedCards = report.CapturedCardCount(),
        });
    }

    /// <summary>测量值 → 载荷值：未执行 ⇒ 占位词，执行过 ⇒ 数值（0 是合法值）。</summary>
    public static object Measurement(long? value) => value is { } known ? (object)known : UnknownTokens.Dash;

    public static object Measurement(int? value) => value is { } known ? (object)known : UnknownTokens.Dash;

    public static object Milliseconds(double? value)
        => value is { } known ? (object)Math.Round(known, 2) : UnknownTokens.Dash;

    private static string? CounterText(PresentFacts? facts, Func<PresentFacts, long> pick)
        => facts is { } known ? pick(known).ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>契约结论 → 受控码（每个 Outcome 各有独立码，不再把多个压成同一个标签）。</summary>
    private static string OutcomeCode(RefreshOutcome outcome) => outcome switch
    {
        RefreshOutcome.Changed => "changed",
        RefreshOutcome.Unchanged => "unchanged",
        RefreshOutcome.Skipped => "skipped",
        RefreshOutcome.Failed => "failed",
        RefreshOutcome.Blocked => "blocked",
        RefreshOutcome.Cancelled => "canceled",
        _ => UnknownTokens.Narrow,
    };

    /// <summary>累计计数 → 「距上一条已落盘行」的增量，并原位推进基线（只在真正落盘时调用）。</summary>
    private static long TakeDelta(long current, ref long last)
    {
        var delta = current - last;
        if (delta < 0) delta = current;
        last = current;
        return delta;
    }

    /// <summary>折叠账的唯一出口：本窗口抑制条数按 (窗口, source) 报出；进程级显示层丢弃归因到 <c>global</c>。</summary>
    public void EmitCollapseAccount()
    {
        _evidence.FlushFold();

        var now = Environment.TickCount64;
        if (now - _lastCollapseAccountMs < SurfaceLogEmission.BeatMs) return;

        var dropped = _globalSuppressed();
        var windowMs = (int)Math.Min(int.MaxValue, now - _lastCollapseAccountMs);
        _lastCollapseAccountMs = now;
        if (dropped <= 0) return;

        SurfaceLogEmission.ReportFolded("global", CollapseAccountSource, dropped);
    }

    /// <summary>相位账出口（msgId <c>frame.pipeline.phases</c>）：九相位「跑了 / 没跑 + 为什么」的唯一低频出口。</summary>
    public void EmitPhaseAccount(FrameIdentity identity)
    {
        var (source, _, abort, withinBudget, rows) = _renderer.ReadPhaseAccount();
        if (rows.Count == 0) return;
        if (string.Equals(source, SurfaceFramePhaseAccount.SourceNone, StringComparison.Ordinal)) return;

        var phases = string.Join(",", rows.Select(row =>
            row.Phase + "=" + row.Status.ToString().ToLowerInvariant() + ":"
            + (row.Status == FramePhaseStatus.Ran
                ? Math.Round(row.ElapsedMs, 2).ToString(CultureInfo.InvariantCulture)
                : row.DegradeReason ?? "-")));
        var overruns = rows.Count(row => row.Over);

        var phaseShape = string.Join(
            "|",
            source,
            abort,
            string.Join(
                ",",
                rows.Select(row => row.Phase + "=" + row.Status.ToString().ToLowerInvariant()
                    + ":" + (row.Status == FramePhaseStatus.Ran ? "ran" : row.DegradeReason ?? "-"))));

        _evidence.EmitConclusion(_phaseEvidence, phaseShape, _ => new
        {
            window = _windowId,
            frame = Measurement(identity.Frame),
            source,
            abort,
            phases,
            phaseOverruns = overruns,
            withinBudget = withinBudget is null ? "-" : (withinBudget.Value ? "true" : "false"),
        });
    }

    /// <summary>采集封送耗时证据行（msgId <c>frame.pipeline.capture.wait</c>）：窗口最多一条，只记本拍成功封送事实。</summary>
    public void EmitCaptureWait(FrameIdentity identity, CaptureMarshalSample tickMarshal)
    {
        if (tickMarshal.Abandoned || tickMarshal.QueueMs is null || tickMarshal.ExecMs is null) return;
        var queue = tickMarshal.QueueMs.Value;
        var exec = tickMarshal.ExecMs.Value;

        _evidence.Emit(_captureWaitEvidence, _ => new
        {
            window = _windowId,
            frame = Measurement(identity.Frame),
            captureWaitMs = Math.Round(queue, 2),
            captureMarshals = identity.Frame is null ? UnknownTokens.Dash : (object)CaptureMarshalCount,
            captureExecMs = Math.Round(exec, 2),
        });
    }

    /// <summary>宿主注入的封送成功计数（事实源仍在宿主静态计数器）。</summary>
    public Func<long>? CaptureMarshalCountSource { get; set; }

    private long CaptureMarshalCount => CaptureMarshalCountSource?.Invoke() ?? 0;

    /// <summary>「合成是否已离开 UI 线程」的证据行（msgId <c>frame.pipeline.compose.thread</c>）：窗口最多一条。</summary>
    public void EmitComposeThread(FrameIdentity identity, bool rendered)
    {
        var lastThreadId = _renderer.LastComposeThreadId;
        if (!rendered || lastThreadId <= 0) return;

        var window = identity.Window;
        var frame = Measurement(identity.Frame);
        var uiThreadId = UiThreadId;
        var composeThreadId = lastThreadId;

        _evidence.EmitShape(_composeThreadEvidence, uiThreadId + "|" + composeThreadId, _ => new
        {
            window,
            frame,
            uiThreadId,
            composeThreadId,
        });
    }

    /// <summary>脏源 + 本拍车道 + 指针命中集 + 结论受控码，压进一个占位符。</summary>
    private string DescribeTrigger(RefreshTrigger trigger, RefreshOutcome outcome)
    {
        var source = Volatile.Read(ref _dirtyReason) ?? "full";

        if (string.Equals(source, "pointer", StringComparison.Ordinal))
        {
            var hits = Volatile.Read(ref _lastPointerHitCards);
            var dirty = Volatile.Read(ref _lastPointerDirtyCards);
            source = hits == PointerGeometryUnknown
                ? source + "#full"
                : hits == 0
                    ? source + "#skip"
                    : source + "#hits=" + hits + "#dirty=" + dirty;
        }

        return source + "@" + trigger + "/" + OutcomeCode(outcome);
    }

    /// <summary>脏源**结构标签**（不含 #hits=/#dirty= 计数）：只供日志闸的形状签名使用。</summary>
    private string DescribeTriggerKind(RefreshTrigger trigger)
    {
        var source = Volatile.Read(ref _dirtyReason) ?? "full";
        if (string.Equals(source, "pointer", StringComparison.Ordinal)
            || string.Equals(source, "pointer-state", StringComparison.Ordinal))
        {
            var hits = Volatile.Read(ref _lastPointerHitCards);
            source = hits == PointerGeometryUnknown ? "pointer#full" : hits == 0 ? "pointer#skip" : "pointer#hit";
        }

        return source + "@" + trigger;
    }
}

/// <summary>
/// 一拍证据所需的宿主事实（只装数据，不含判定）：由宿主在拍起点一次取齐，写手不得再读宿主的可变字段。
/// </summary>
public readonly record struct SurfaceFrameEvidenceFacts(
    int? TickCapturedCards,
    long LateGatherBeats,
    long LateGatherDelivered,
    double? LastDeliverMs,
    PresentFacts? Present);
