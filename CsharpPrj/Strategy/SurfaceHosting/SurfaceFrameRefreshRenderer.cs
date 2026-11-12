#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Modules.Gather;
using Modules.Threading;
using Modules.Threading.Orchestration;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Gather;
using Share.SurfacePaint.Hosting;
using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;
using SurfacePaint.Contracts;
using UiBackend;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 窗口帧宿主子模块装配端口（**窄端口**）：声明单源与装配主体都在 Projects，渲染器只接收已闭合的子模块。
/// </summary>
public interface ISurfaceFrameModuleSource
{
    /// <summary>
    /// 按渲染器的**同一视图实例**装配宿主侧子模块（null ⇒ 不可用，渲染器落可见降级）。
    /// </summary>
    /// <param name="view">视图声明（必须与渲染器共用同一实例：组合去重依赖引用相等）。</param>
    /// <param name="context">帧作用域共享槽（plan → decor 桥接）。</param>
    IGatherModule? Create(GatherViewSpec view, SurfaceFrameContext context);
}

/// <summary>窗口帧渲染器（Refresh 的唯一 Renderer）：Gather 取数 → 组合快照 → 指纹裁决。</summary>
public sealed class SurfaceFrameRefreshRenderer : IRefreshRenderer
{
    private readonly SurfaceFrameComposer _composer;
    private readonly Func<SurfaceFrameInput?> _capture;
    private readonly ISurfaceFrameGatherSource? _viewSource;
    private readonly ISurfaceFrameModuleSource? _moduleSource;
    private readonly ISurfacePointerSource _pointerSource;
    private readonly SurfaceFrameContext _context = new();
    private readonly object _openGate = new();
    private volatile GatherSession? _session;
    private SurfaceFrameInput? _lastInput;

    private string? _lastFingerprint;
    private string? _blockedReason;
    private bool _openFrozen;
    private int _lastPlanBuildsLogged = -1;

    /// <summary>连续「迟到但已交付」的拍数（方案 A 的落后刻度；丢弃或按时交付都会归零）。</summary>
    private int _lateStreak;

    /// <summary>本拍是否要跳过合成（上一拍迟到交付后置位，见 <see cref="MaxLateDeliveries"/>）。</summary>
    private bool _skipNextCompose;

    private long _lateDelivered;
    private long _lateDroppedByCap;

    /// <summary>构造渲染器。</summary>
    /// <param name="slotKey">刷新槽键。</param>
    /// <param name="capture">窗口采集（UI 线程执行）。</param>
    /// <param name="composer">唯一帧生产者。</param>
    /// <param name="viewSource">声明单源端口（null ⇒ 显式回退）。</param>
    /// <param name="moduleSource">宿主侧子模块装配端口（null ⇒ 闭合失败可见）。</param>
    /// <param name="pointerSource">指针来源（null ⇒ 显式不可用）。</param>
    public SurfaceFrameRefreshRenderer(
        string slotKey,
        Func<SurfaceFrameInput?> capture,
        SurfaceFrameComposer composer,
        ISurfaceFrameGatherSource? viewSource = null,
        ISurfaceFrameModuleSource? moduleSource = null,
        ISurfacePointerSource? pointerSource = null)
    {
        SlotKey = slotKey;
        _composer = composer;
        // 声明单源只在**首次 RenderAsync** 解析：宿主 Ensure 常早于声明注入（SurfaceThemeBinding.Ensure），
        // 构造期快照会把当时的 null 冻结成永久 Blocked（surface.frame.composed 恒 0）。
        _capture = capture;
        _viewSource = viewSource;
        _moduleSource = moduleSource;
        _pointerSource = pointerSource ?? UnavailablePointerSource.Instance;
    }

    public string SlotKey { get; }

    /// <summary>单拍帧预算（毫秒；0 = 关闭预算，回退旧行为）。</summary>
    private static readonly int FrameDeadlineMs = ReadFrameDeadlineMs();

    /// <summary>
    /// 合成下沉开关（T2）：默认**启用 Compose 车道**；显式设 <c>SURFACE_FRAME_COMPOSE_OFFLOAD=0</c> 时回到就地合成
    /// （组合根同时把 Refresh/Compose 车道置 inline，两条判据同源）。
    /// </summary>
    private static readonly bool ComposeLaneDisabled =
        string.Equals(Environment.GetEnvironmentVariable("SURFACE_FRAME_COMPOSE_OFFLOAD"), "0", StringComparison.Ordinal);

    /// <summary>合成执行预算（毫秒）：护栏而非目标值（实测合成 2.7–7.6s，取 10s 只挡悬挂）。</summary>
    private const int ComposeExecutionMs = 10_000;

    private long _composeGeneration;

    /// <summary>超预算码（**唯一定义处**；归因表按码分列，见 <see cref="DeadlineUnchanged"/>）。</summary>
    internal const string DeadlineExceededReason = "deadline-exceeded";

    /// <summary>外部取消码（**唯一定义处**）：不构成帧源缺失证据，不得计入降级分子。</summary>
    internal const string CanceledReason = "canceled";

    /// <summary>
    /// 迟到交付的落后上限（单位：拍）。**依据**：拍长 = <c>tickMs=1000</c>（实测 `surface.frame.host_ready`），
    /// 3 拍 ≈ 3s，与本日志实测单帧下界 3.28s 同量级 —— 允许屏幕内容落后约「一帧的时长」；
    /// 再大就等于用旧内容长期占屏、且每次迟到还要多跳一拍，观感与内存都不划算。
    /// 到达上限后丢弃该帧并清零刻度，使落后不会无限累积（丢弃一帧即重新对齐）。
    /// </summary>
    internal const int MaxLateDeliveries = 3;

    /// <summary>累计「超预算但仍交付（迟到帧）」次数（方案 A 的收益证据）。</summary>
    public long LateDelivered => Interlocked.Read(ref _lateDelivered);

    /// <summary>累计「因超过落后上限被丢弃」次数（方案 A 的熔断边界证据）。</summary>
    public long LateDroppedByCap => Interlocked.Read(ref _lateDroppedByCap);

    private static int ReadFrameDeadlineMs()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_FRAME_DEADLINE_MS");
        if (string.IsNullOrEmpty(raw)) return 200;
        return int.TryParse(raw, out var value) ? Math.Max(0, value) : 200;
    }

    /// <summary>本拍聚拢耗时（毫秒；计时关闭时为 0）。</summary>
    public double LastGatherMs { get; private set; }

    /// <summary>本拍 surface 计划的实际构建次数（证据：正常恒为 1；&gt;1 = 帧内缓存被绕过）。</summary>
    public int LastPlanBuilds { get; private set; }

    /// <summary>本拍合成耗时（毫秒；计时关闭时为 0）。</summary>
    public double LastComposeMs { get; private set; }

    /// <summary>本拍产出耗时（毫秒；计时关闭时为 0）。</summary>
    public double LastEmitMs { get; private set; }

    /// <summary>本拍快照代次（0 = 本拍未完成合成）。</summary>
    public long LastGeneration { get; private set; }

    /// <summary>
    /// 本拍合成所在的托管线程 id（**在工作体内部取**）。与 <c>UiThreadId</c> 对照即「合成是否已离开 UI 线程」的结构事实。
    /// </summary>
    public int LastComposeThreadId { get; private set; }

    /// <summary>最近一拍实测的采集封送等待（毫秒）：供诊断读出（<c>_captureWaitMicros</c> 已被 gather 消费清零）。</summary>
    public double LastCaptureWaitMs => Interlocked.Read(ref _lastCaptureWaitMicros) / 1000.0;

    private long _captureWaitMicros;
    private long _lastCaptureWaitMicros;

    /// <summary>
    /// 宿主上报**实测**的采集封送等待（<c>_form.Invoke</c> 阻塞时长）。只接受实测值，累计到本拍账上，
    /// gather 结束后一次性消费（<see cref="Interlocked.Exchange(ref long, long)"/> 清零），避免跨拍串账。
    /// </summary>
    public void ReportCaptureWait(double measuredMs)
    {
        if (measuredMs <= 0) return;
        Interlocked.Add(ref _captureWaitMicros, (long)Math.Round(measuredMs * 1000.0));
    }

    /// <summary>本拍帧内卡片数。</summary>
    public int LastCards { get; private set; }

    /// <summary>
    /// 惰性打开聚拢会话（首次成功即固定）。端口未就绪只做 null 判定并记原因码；
    /// 装配抛错/宿主子模块缺失 ⇒ 冻结，避免每拍重复开会话空转。
    /// </summary>
    private GatherSession? TryOpenSession()
    {
        var session = _session;
        if (session is not null) return session;

        lock (_openGate)
        {
            session = _session;
            if (session is not null) return session;
            if (_openFrozen) return null;

            if (_viewSource is null)
            {
                Block("port-missing");
                return null;
            }

            var view = _viewSource.View;
            if (view is null)
            {
                // 归因分流：端口未由组合根注入 ⇒ port-unbound（启动时序问题）；
                // 端口已注入但声明取不到 ⇒ declaration-missing（声明/装配缺陷，必须补齐，不宽容）。
                var injected = _viewSource is not ISurfaceFrameSourceState state || state.SourcesInjected;
                Block(injected ? "declaration-missing" : "port-unbound");
                return null;
            }

            if (_moduleSource is null)
            {
                Block("port-missing");
                return null;
            }

            IGatherModule? host;
            try
            {
                host = _moduleSource.Create(view, _context);
            }
            catch (Exception ex)
            {
                _openFrozen = true;
                Block("open-threw", ex);
                return null;
            }

            if (host is null)
            {
                _openFrozen = true;
                Block("host-module-missing");
                return null;
            }

            var point = new SurfaceFramePointContext(
                _context,
                CaptureAndRemember(_capture),
                () => _lastInput,
                _pointerSource,
                host);

            try
            {
                // B4：执行入口 = 聚拢点目录（Frame 侧唯一装配表）；渲染器不再自行 Build/Hub。
                session = GatherHost.Open(
                    SurfaceFramePoints.All,
                    _ => view,
                    SurfaceFramePoints.PointId,
                    view.View,
                    point);
            }
            catch (Exception ex)
            {
                _openFrozen = true;
                Block("open-threw", ex);
                return null;
            }

            _session = session;
            _blockedReason = null;
            _lastPlanBuildsLogged = -1;
            SurfaceFrameHealth.RecordSessionOpen(view.View);
            Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
                "surface-frame-session-open", new { slug = SlotKey, view = view.View });
            return session;
        }
    }

    /// <summary>记录不可用原因（同一原因只记一次，避免每拍刷屏）。</summary>
    private void Block(string reason, Exception? exception = null)
    {
        if (string.Equals(_blockedReason, reason, StringComparison.Ordinal)) return;
        _blockedReason = reason;
        SurfaceFrameHealth.RecordBlocked(reason);
        Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
            "surface-frame-module-unavailable",
            new { slug = SlotKey, reason, exception = exception is null ? string.Empty : exception.GetType().Name });
    }

    public async Task<RefreshArtifact> RenderAsync(RefreshRequest request, CancellationToken ct = default)
    {
        // 失败身份的阶段/范围/主体在本方法内**唯一维护**：跨阶段 catch 不再把失败压成无阶段常量。
        var failStage = SurfaceDegradationStage.Plan;
        var failScope = SurfaceDegradationScope.Frame;
        var failSubject = string.Empty;
        try
        {
            _context.Reset();
            _lastInput = null;
            var timing = SurfaceFrameTiming.Enabled;
            if (timing)
            {
                LastGatherMs = 0;
                LastComposeMs = 0;
                LastEmitMs = 0;
                LastGeneration = 0;
                LastCards = 0;
            }
            var session = _session ?? TryOpenSession();
            if (session is null)
            {
                var reason = _blockedReason ?? "surface-frame-module-unavailable";
                return new RefreshArtifact(
                    Payload: SurfaceFrameSnapshot.Blocked(string.Empty, reason),
                    Outcome: RefreshOutcome.Blocked,
                    Fingerprint: reason);
            }

            var gatherStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
            failStage = SurfaceDegradationStage.Plan;
            // U-1：一拍有上界。超界不得继续合成/交付（上一帧仍在屏上），并显式记账。
            // `using var` 声明的是只读局部（编译期约束，与 Dispose 是否有实现无关），不能重赋值。
            // 不变量：deadlineScope = 原始实例（由 using 的隐式 finally 释放恰好一次）；
            //         deadline      = 延长后的副本（Extend 的返回值，用于过期判定）。
            //         两者**只在过期判定上等价**，释放面不等价 —— 所以 DeadlineScope.Dispose 必须保持无副作用：
            //         若将来有人在 Dispose 里加计时上报/资源释放，延长出来的时间不会体现在被释放的实例上，
            //         而且不会有任何报错（静默失真）。
            using var deadlineScope = DeadlineScope.Begin("frame", FrameDeadlineMs, ct);
            var deadline = deadlineScope;
            var stages = await session.RunAsync(request.Scopes, ct).ConfigureAwait(false);

            // 采集封送等待（宿主实测）：**不计入**本拍预算——按实测毫秒等额追补，只追补已实际发生的等待；
            // DeadlineScope.Extend 自带「只增不减 / 累计 ≤ 初始预算 50% / 过期不复活」三条硬约束。
            var captureWaitMicros = Interlocked.Exchange(ref _captureWaitMicros, 0);
            if (captureWaitMicros > 0)
            {
                Interlocked.Exchange(ref _lastCaptureWaitMicros, captureWaitMicros);
                deadline = deadline.Extend((int)Math.Round(captureWaitMicros / 1000.0));
            }

            if (timing) LastGatherMs = SurfaceFrameTiming.ElapsedMs(gatherStarted);
            LastPlanBuilds = _context.PlanBuildCount;
            if (LastPlanBuilds != _lastPlanBuildsLogged)
            {
                // 同帧构建次数证据：值变化才记（正常首帧 =1 后不再刷屏；若某帧变 2 立刻可见）。
                _lastPlanBuildsLogged = LastPlanBuilds;
                Share.SurfacePaint.Compat.SurfaceCompatLog.Log("surface-plan-build", new
                {
                    slug = SlotKey,
                    builds = LastPlanBuilds,
                    degradations = _context.Plan.Degradations.Count,
                });
            }
            if (deadline.Expired)
            {
                return DeadlineUnchanged(deadline);
            }
            SurfaceFrameInput? input = null;
            SurfacePlanBundle? plan = null;
            SurfaceDecorBundle? decor = null;
            SurfaceLightFrame? lightFrame = null;
            SurfacePointerState pointer = SurfacePointerState.Unavailable;
            SurfaceFrameBudget? budget = null;
            SurfaceCompositionCapability? composition = null;
            SurfaceViewport viewport = SurfaceViewport.Empty;

            foreach (var stage in stages)
            {
                if (stage.Values.TryGetValue("surface-frame-input", out var value) && value is SurfaceFrameInput frameInput)
                    input = frameInput;
                if (stage.Values.TryGetValue("surface-plan", out var planValue) && planValue is SurfacePlanBundle planBundle)
                    plan = planBundle;
                if (stage.Values.TryGetValue("surface-decor", out var decorValue) && decorValue is SurfaceDecorBundle decorBundle)
                    decor = decorBundle;
                if (stage.Values.TryGetValue("surface-light", out var lightValue))
                {
                    if (lightValue is SurfaceLightFrame frame)
                    {
                        lightFrame = frame;
                    }
                    else if (lightValue is SurfaceLightUnavailable unavailable)
                    {
                        Share.SurfacePaint.Compat.SkinDiagnostics.RecordLightDegraded(
                            Share.SurfacePaint.Compat.SkinDiagnostics.LightDegradedStages.Paint,
                            string.IsNullOrWhiteSpace(unavailable.Reason) ? "engine-frame-unavailable" : unavailable.Reason,
                            "frame-light-unavailable",
                            "frame");
                    }
                }
                if (stage.Values.TryGetValue("surface-pointer", out var pointerValue) && pointerValue is SurfacePointerState pointerState)
                    pointer = pointerState;
                if (stage.Values.TryGetValue("surface-frame-budget", out var budgetValue) && budgetValue is SurfaceFrameBudget frameBudget)
                    budget = frameBudget;
                if (stage.Values.TryGetValue("surface-composition", out var compValue) && compValue is SurfaceCompositionCapability capability)
                    composition = capability;
                if (stage.Values.TryGetValue("surface-viewport", out var viewportValue) && viewportValue is SurfaceViewport stageViewport)
                    viewport = stageViewport;
            }

            input ??= _lastInput;
            if (input is null)
            {
                return new RefreshArtifact(
                    Payload: null,
                    Outcome: RefreshOutcome.Blocked,
                    Fingerprint: "surface-window-unavailable");
            }

            if (!viewport.IsValid) viewport = input.Viewport;
            if (pointer.Equals(default(SurfacePointerState))) pointer = input.Pointer;

            var light = ResolveLight(lightFrame, viewport, pointer, input.Light);
            var facts = SurfaceRenderFactsReader.Read(input.Backdrop);
            // 能力/预算的唯一投递通道 = 聚拢阶段：这里不再二次读装配期事实（避免「引擎可用」被静态常量冒充）。
            var gather = new SurfaceGatherFrame(
                plan ?? SurfacePlanBundle.Empty,
                decor ?? SurfaceDecorBundle.Empty,
                light,
                pointer,
                budget ?? SurfaceFrameBudget.Default,
                facts,
                composition ?? SurfaceCompositionCapability.Unavailable,
                viewport);

            // 方案 A：上一拍迟到交付后，本拍**不发起新合成**（聚拢照常，脏源不丢），把 CPU 让给刚交付的帧落地。
            if (_skipNextCompose)
            {
                _skipNextCompose = false;
                return RefreshArtifact.Unchanged(_lastFingerprint ?? "late-delivered", "0");
            }

            var composeStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
            failStage = SurfaceDegradationStage.Compose;
            failSubject = input.WindowId;
            if (deadline.Expired)
            {
                return DeadlineUnchanged(deadline);
            }

            var composeLane = ComposeLaneDisabled ? null : ThreadingBridge.Orchestration?.Lane(ThreadLane.Compose);
            var composeThreadId = 0;
            SurfaceFrameSnapshot snapshot;
            if (composeLane is { IsInline: false } lane)
            {
                var composedOnLane = await ComposeOnLaneAsync(lane, input, gather, ct).ConfigureAwait(false);
                if (composedOnLane.Snapshot is null)
                {
                    // Superseded/Dropped/TimedOut/Cancelled（含队列拒绝）= 本拍不出帧，**不是错误**：
                    // 上一帧仍在屏上，沿用未变化语义；升成 Failed 会触发调度层重试风暴。
                    // 本拍未合成 ⇒ 不刷新「线程/耗时/代次」三元组，保留上一成功拍的同拍证据。
                    return RefreshArtifact.Unchanged(_lastFingerprint ?? "compose-not-run", "0");
                }

                snapshot = composedOnLane.Snapshot;
                composeThreadId = composedOnLane.ComposeThreadId;
            }
            else
            {
                // 就地合成：合成线程 = 调用方线程（该值用于与 UI 线程对照，说明「车道确实被绕过」）。
                composeThreadId = Environment.CurrentManagedThreadId;
                snapshot = _composer.Compose(input, gather, ct);
            }
            SurfaceFrameHealth.RecordComposed();
            if (timing)
            {
                // 三元组同一拍一起发布：threadId / composeMs / generation 必须指向同一次合成，
                // 否则诊断会读到「线程取自 A 拍、耗时取自 B 拍」的假配对（例如合成抛异常时只有 threadId 被更新）。
                LastComposeThreadId = composeThreadId;
                LastComposeMs = SurfaceFrameTiming.ElapsedMs(composeStarted);
                LastGeneration = snapshot.Generation;
                LastCards = snapshot.Cards.Count;
            }

            // 方案 A（超预算不再一律丢弃）：
            // ① 迟到帧**仍要过指纹判定** —— 与上一帧相同就没有新内容可交付，按未变化处理；
            // ② 有差异且未到落后上限 ⇒ 交付这一帧（它比屏上那帧新），并让下一拍跳过合成；
            // ③ 到上限 / 外部取消 ⇒ 仍然丢弃（避免无限落后、避免关窗时交付旧帧）。
            if (deadline.Expired)
            {
                var lateFingerprint = snapshot.Fingerprint;
                var sameAsLast = string.Equals(_lastFingerprint, lateFingerprint, StringComparison.Ordinal);
                if (!sameAsLast && !deadline.Canceled)
                {
                    if (_lateStreak >= MaxLateDeliveries)
                    {
                        // 超落后上限：丢弃并清零刻度，下一次迟到从 0 重新计数 ⇒ 落后有界。
                        _lateStreak = 0;
                        Interlocked.Increment(ref _lateDroppedByCap);
                        snapshot.ReleaseFrames();
                        return DeadlineUnchanged(deadline);
                    }

                    _lateStreak++;
                    Interlocked.Increment(ref _lateDelivered);
                    _skipNextCompose = true;
                    // 落到下面的出帧路径：迟到帧照常 Emit。
                }
                else
                {
                    // 未变化（无可交付的新内容）或外部取消：沿用旧归因，不交付。
                    snapshot.ReleaseFrames();
                    return DeadlineUnchanged(deadline);
                }
            }
            else
            {
                // 按时交付：落后刻度归零（落后是「连续」概念）。
                _lateStreak = 0;
            }
            var fingerprint = snapshot.Fingerprint;
            if (string.Equals(_lastFingerprint, fingerprint, StringComparison.Ordinal))
            {
                // 未变化帧不会交付 ⇒ 必须主动释放本轮自有位图（页场/CPU 卡面），否则每次空转都泄漏。
                snapshot.ReleaseFrames();
                return RefreshArtifact.Unchanged(fingerprint, snapshot.Generation.ToString());
            }

            var emitStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
            failStage = SurfaceDegradationStage.Publish;
            var ticket = session.Emit("surface-frame", snapshot);
            if (timing) LastEmitMs = SurfaceFrameTiming.ElapsedMs(emitStarted);
            var payload = ticket.Payload;

            _lastFingerprint = fingerprint;
            return RefreshArtifact.Changed(payload, fingerprint, snapshot.Generation.ToString());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (SurfaceFrameTiming.Enabled)
            {
                LastGatherMs = 0;
                LastComposeMs = 0;
                LastEmitMs = 0;
                LastGeneration = 0;
                LastCards = 0;
            }

            // 失败身份保真：阶段/原因码/主体随产物穿过调度层。
            // 聚拢故障带回了出错的取数域（此前整帧失败只能记一个常量原因），主体改用该域。
            var cause = ex;
            var detail = ex.GetType().Name;
            if (ex is GatherStageFaultException fault)
            {
                failStage = SurfaceDegradationStage.Plan;
                failScope = SurfaceDegradationScope.Frame;
                failSubject = fault.Domain;
                cause = fault.InnerException ?? ex;
                detail = string.Concat(fault.Stage, "/", cause.GetType().Name);
            }

            // 统一经 SurfaceDegradation 结构化载体，再单点投影为 RefreshFailure（不另造分类）。
            var degradation = SurfaceDegradation.Create(
                SurfaceReason.FrameRefreshFailed, failStage, failScope, failSubject, detail);
            var failure = new RefreshFailure(
                degradation.Code.Text,
                degradation.Code.Stage.ToString(),
                degradation.Code.Scope.ToString(),
                degradation.Subject,
                RefreshFailure.Classify(cause),
                RefreshFailure.IsFatalToDevice(cause),
                State: string.Empty,
                Detail: degradation.Detail);

            Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
                "surface.refresh.failed", new
                {
                    slot = SlotKey,
                    error = ex.Message,
                    stage = failure.Stage,
                    scope = failure.Scope,
                    subject = failure.Subject,
                    retryClass = failure.RetryClass.ToString(),
                    fatalToDevice = failure.FatalToDevice,
                });
            return RefreshArtifact.Failed(degradation.Code.Text, failure);
        }
    }

    /// <summary>
    /// 在 Compose 车道上执行一次合成；返回 null ⇒ 本拍未产出帧（被取代/丢弃/超时/取消/队列拒绝）。
    /// <para>票据结构事实：<c>CoalesceKey=WindowId</c>（同窗口旧帧可被新帧取代）、
    /// <c>FreshnessDeadline=FrameDeadlineMs</c>（过新即不可交付）、<c>ExecutionDeadline=ComposeExecutionMs</c>
    /// （悬挂护栏）、<c>AllowDrop=true</c>（帧可丢）。</para>
    /// <para><c>LastComposeThreadId</c> 必须在此工作体内取：调用方线程 id 无法证明合成线程。</para>
    /// </summary>
    private async Task<(SurfaceFrameSnapshot? Snapshot, int ComposeThreadId)> ComposeOnLaneAsync(
        IWorkLane lane, SurfaceFrameInput input, SurfaceGatherFrame gather, CancellationToken ct)
    {
        var windowId = input.WindowId;
        var ticket = new WorkTicket(
            Id: "surface.compose:" + windowId,
            Purpose: "surface.frame.compose",
            Lane: ThreadLane.Compose,
            Affinity: WorkAffinity.Background,
            Cost: WorkCost.High,
            CoalesceKey: windowId,
            Generation: Interlocked.Increment(ref _composeGeneration),
            FreshnessDeadline: FrameDeadlineMs > 0 ? TimeSpan.FromMilliseconds(FrameDeadlineMs) : null,
            ExecutionDeadline: TimeSpan.FromMilliseconds(ComposeExecutionMs),
            AllowDrop: true,
            CorrelationId: SlotKey);

        SurfaceFrameSnapshot? composed = null;
        Exception? fault = null;
        var composeThreadId = 0;

        var result = await lane.RunAsync(ticket, laneToken =>
        {
            // 只取到工作体局部：与 composeMs/LastGeneration 同一拍一起发布（避免「异常拍」只更新线程 id）。
            composeThreadId = Environment.CurrentManagedThreadId;
            try
            {
                composed = _composer.Compose(input, gather, laneToken);
            }
            catch (Exception ex)
            {
                fault = ex;
                throw;
            }

            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        if (fault is { } failure)
        {
            // 外部取消（关窗/让位）照旧上抛；预算导致的取消归入「本拍不出帧」。
            if (failure is OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return (null, 0);
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        if (!result.Succeeded)
        {
            composed?.ReleaseFrames();
            return (null, 0);
        }

        return (composed, composeThreadId);
    }

    /// <summary>预算超界：不产新帧（上一帧仍在屏上），显式记账并返回 Unchanged。</summary>
    /// <remarks>
    /// 归因分两码（<c>码:相位</c>）：
    /// <list type="bullet">
    /// <item><c>deadline-exceeded:frame</c> —— 本拍真的超预算。</item>
    /// <item><c>canceled:frame</c> —— 外部取消（换帧/关窗/让位）。**不得计入降级分子**：
    /// 它不表示帧源缺失，混入会让「帧不可用」的统计分母与分子同时失真。</item>
    /// </list>
    /// </remarks>
    private RefreshArtifact DeadlineUnchanged(DeadlineScope deadline)
    {
        var reason = (deadline.Canceled ? CanceledReason : DeadlineExceededReason)
                     + ":" + (deadline.ExpiredPhase ?? "unknown");
        // 降级发射单源：与帧泵共用 5s 折叠 + .repeat 计次，禁止此处再写一份逐拍不折叠的同义行。
        // resubmitInFlight：同一在途闸的当前阻塞键数（0 ⇒ 闸已收敛，本次失败是新问题而非积压）。
        Share.SurfacePaint.Compat.SurfaceDegradationLog.Write(
            reason, SlotKey, Share.SurfacePaint.Engine.SurfaceEngineFramePump.ResubmitInFlight);
        return RefreshArtifact.Unchanged(_lastFingerprint ?? reason, "0");
    }

    private Func<SurfaceFrameInput?> CaptureAndRemember(Func<SurfaceFrameInput?> capture)
        => () =>
        {
            var input = capture();
            _lastInput = input;
            return input;
        };

    private static SurfaceLightState? ResolveLight(
        SurfaceLightFrame? frame, SurfaceViewport viewport, SurfacePointerState pointer, SurfaceLightState? fallback)
    {
        // 已钉光优先（显式覆盖/测试）：无帧且 fallback 有值时保持历史行为。
        if (frame is null && fallback is not null) return fallback;

        var coverage = SurfaceLightCoverage.FromHost(
            viewport.HostOriginXDip, viewport.HostOriginYDip,
            viewport.HostWidthDip, viewport.HostHeightDip);

        // 指针光与环境光帧解耦：frame=null 时仍走 Apply 产出「仅指针」光态；
        // 只有「无帧 + 无指针 + 无覆盖区」才返回 null，并且显式记账，不再静默。
        var applied = SurfaceLightPointer.Apply(
            frame, coverage, viewport.HostDpi, pointer,
            viewport.HostWidthDip, viewport.HostHeightDip);
        if (applied is null)
        {
            Share.SurfacePaint.Compat.SkinDiagnostics.RecordLightDegraded(
                Share.SurfacePaint.Compat.SkinDiagnostics.LightDegradedStages.Paint,
                frame is null ? "pointer-unavailable" : "surface-light-unavailable",
                string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"frame={(frame is null ? "null" : "present")};inside={(pointer.Inside ? "true" : "false")};host={viewport.HostWidthDip:F0}x{viewport.HostHeightDip:F0};fallback={(fallback is null ? "null" : "present")}"),
                "frame");
            return fallback;
        }

        if (frame is null)
        {
            // 正例证据：无环境光帧仍产出了指针光（HasValue=false，环境层保持声明值）。
            Share.SurfacePaint.Compat.SkinDiagnostics.RecordLightDegraded(
                Share.SurfacePaint.Compat.SkinDiagnostics.LightDegradedStages.Paint,
                "light-pointer-only",
                string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"inside=true;host={viewport.HostWidthDip:F0}x{viewport.HostHeightDip:F0};weight={applied.Value.PointerWeight:F2}"),
                "frame");
        }
        return applied;
    }
}

/// <summary>无指针源（显式不可用；禁返回 null 冒充有值）。</summary>
internal sealed class UnavailablePointerSource : ISurfacePointerSource
{
    internal static readonly UnavailablePointerSource Instance = new();

    public PortStatus Status => PortStatus.Missing(PortKind.Pointer, "pointer-source-missing");

    public SurfacePointerState Read() => SurfacePointerState.Unavailable;
}

/// <summary>Surface 帧聚拢模块（唯一取数入口）：surface-frame-input 的**唯一 producer**。</summary>
internal sealed class SurfaceFrameGatherModule : IGatherModule
{
    private readonly GatherViewSpec _view;
    private readonly Func<SurfaceFrameInput?> _capture;
    private readonly SurfaceFrameContext _context;

    internal SurfaceFrameGatherModule(
        GatherViewSpec view, Func<SurfaceFrameInput?> capture, SurfaceFrameContext context)
    {
        _view = view;
        _capture = capture;
        _context = context;
    }

    public string Name => "surface-frame-gather";

    public void Declare(GatherModuleBuilder builder)
    {
        builder.FromView(_view);
        builder.ProvideFor(_view, "surface-frame-input", (_, _) =>
        {
            var input = _capture();
            if (input is not null) _context.SetCards(input.Cards);
            return Task.FromResult<object?>(input);
        });
    }
}

/// <summary>
/// 帧管线分段计时开关：默认开启（诊断期需要真数据），`SURFACE_FRAME_TIMING=0/false/off` 关闭。
/// <para>关闭 ⇒ 不取时间戳、不写 timing 行；测量本身只读 <see cref="System.Diagnostics.Stopwatch"/> 计数器，不分配。</para>
/// </summary>
public static class SurfaceFrameTiming
{
    /// <summary>是否记录分段耗时。</summary>
    public static readonly bool Enabled = ReadSwitch();

    /// <summary>高精度时间戳（无分配）。</summary>
    public static long Timestamp() => System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>时间戳差值 → 毫秒（无分配）。</summary>
    public static double ElapsedMs(long started)
        => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0
           / System.Diagnostics.Stopwatch.Frequency;

    private static bool ReadSwitch()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_FRAME_TIMING");
        if (raw is null) return true;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>帧落地端口：快照写入 <c>KeyedSnapshotStore</c>，由宿主触发失效。</summary>
public sealed class SurfaceFrameRefreshSink : IRefreshSink
{
    private readonly Action<SurfaceFrameSnapshot> _deliver;

    public SurfaceFrameRefreshSink(Action<SurfaceFrameSnapshot> deliver)
    {
        _deliver = deliver;
    }

    public Task<DeliveryResult> DeliverAsync(RefreshDelivery delivery, CancellationToken ct = default)
    {
        if (delivery.Payload is not SurfaceFrameSnapshot snapshot)
        {
            return Task.FromResult(DeliveryResult.NotDelivered(
                new InvalidOperationException("Surface frame payload type mismatch: " + delivery.Payload?.GetType().Name)));
        }

        try
        {
            _deliver(snapshot);
            return Task.FromResult(DeliveryResult.Changed(delivery.Fingerprint));
        }
        catch (Exception ex)
        {
            return Task.FromResult(DeliveryResult.NotDelivered(ex));
        }
    }
}
