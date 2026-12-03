#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ContractFramework.Observability;
using Modules.Gather;
using Modules.Hardware.Scheduling;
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
    private readonly Func<SurfaceCaptureAttempt> _capture;
    private readonly ISurfaceFrameGatherSource? _viewSource;
    private readonly ISurfaceFrameModuleSource? _moduleSource;
    private readonly ISurfacePointerSource _pointerSource;

    /// <summary>窗口级宿主事实源（null ⇒ 回落进程级事实）。</summary>
    private readonly ISurfaceHostFactSource? _facts;
    private readonly SurfaceFrameContext _context = new();
    private readonly object _openGate = new();
    /// <summary>本拍采集输入的**唯一所有者**：清理 / 回写 / 读取三个时机都只在它内部。</summary>
    private readonly SurfaceCaptureInputLedger _inputs = new();
    private volatile GatherSession? _session;

    private string? _lastFingerprint;
    private string? _blockedReason;
    private bool _openFrozen;
    private int _lastPlanBuildsLogged = -1;

    /// <summary>连续「迟到但已交付」的拍数（方案 A 的落后刻度；丢弃或按时交付都会归零）。</summary>
    private int _lateStreak;

    private long _lateDelivered;
    private long _lateDroppedByCap;

    /// <summary>「合成跑过、但指纹与上一已发布帧相同」的拍数（进程级累计；周期账用它解释合成→上屏的差额）。</summary>
    private static long _fingerprintSameBeats;

    /// <summary>累计同指纹拍数（<c>composed</c> 增加而 <c>frameDelivered</c> 不增加的可归因入口之一）。</summary>
    public static long FingerprintSameBeats => Interlocked.Read(ref _fingerprintSameBeats);

    /// <summary>
    /// 本窗口最近一拍的恢复事实（转发合成器的唯一来源；刷新宿主不得再从快照/降级集合重算）。
    /// </summary>
    public SurfaceFrameRecoveryFacts RecoveryFacts => _composer.RecoveryFacts;

    /// <summary>构造渲染器。</summary>
    /// <param name="slotKey">刷新槽键。</param>
    /// <param name="capture">窗口采集（UI 线程执行）：返回**一次尝试的完整结果**（输入，或一个显式缺席原因）。</param>
    /// <param name="composer">唯一帧生产者。</param>
    /// <param name="viewSource">声明单源端口（null ⇒ 显式回退）。</param>
    /// <param name="moduleSource">宿主侧子模块装配端口（null ⇒ 闭合失败可见）。</param>
    /// <param name="pointerSource">指针来源（null ⇒ 显式不可用）。</param>
    /// <param name="facts">窗口级宿主事实源（null ⇒ 回落进程级事实）。</param>
    public SurfaceFrameRefreshRenderer(
        string slotKey,
        Func<SurfaceCaptureAttempt> capture,
        SurfaceFrameComposer composer,
        ISurfaceFrameGatherSource? viewSource = null,
        ISurfaceFrameModuleSource? moduleSource = null,
        ISurfacePointerSource? pointerSource = null,
        ISurfaceHostFactSource? facts = null)
    {
        SlotKey = slotKey;
        _composer = composer;
        // 声明单源只在**首次 RenderAsync** 解析：宿主 Ensure 常早于声明注入（SurfaceThemeBinding.Ensure），
        // 构造期快照会把当时的 null 冻结成永久 Blocked（surface.frame.composed 恒 0）。
        _capture = capture;
        _viewSource = viewSource;
        _moduleSource = moduleSource;
        _pointerSource = pointerSource ?? UnavailablePointerSource.Instance;
        _facts = facts;
    }

    public string SlotKey { get; }

    /// <summary>
    /// **聚拢相位**预算（毫秒；0 = 关闭预算，回退旧行为）。存量为 <c>SURFACE_FRAME_DEADLINE_MS</c>（默认 200）。
    /// <para>按相位分账（<c>logic:LO.Resolve</c> 策略=pipeline 的 budget(相位)）：聚拢实测 60–800ms、
    /// 合成实测 2.7–7.6s，两者差两个数量级，用同一个 200ms 掐「整拍」必然把合成的拍也杀掉
    /// —— 这正是「一拍从未合成成功」的前置拦截。合成相位有它自己的预算
    /// <see cref="ComposeExecutionMs"/>（同一常量同时是车道 ExecutionDeadline，单一来源）。</para>
    /// </summary>
    private static readonly int GatherDeadlineMs = ReadGatherDeadlineMs();

    /// <summary>
    /// 合成下沉开关（T2）：默认**启用 Compose 车道**；显式设 <c>SURFACE_FRAME_COMPOSE_OFFLOAD=0</c> 时回到就地合成
    /// （组合根同时把 Refresh/Compose 车道置 inline，两条判据同源）。
    /// </summary>
    private static readonly bool ComposeLaneDisabled =
        string.Equals(Environment.GetEnvironmentVariable("SURFACE_FRAME_COMPOSE_OFFLOAD"), "0", StringComparison.Ordinal);

    /// <summary>
    /// **合成相位**预算（毫秒）：护栏而非目标值（实测合成 2.7–7.6s，取 10s 只挡悬挂）。
    /// <para>同一值三处复用（单一来源，避免第二份手写数值）：① 本拍 <see cref="DeadlineScope"/> 相位 <c>compose</c>；
    /// ② 车道票的 <see cref="WorkTicket.ExecutionDeadline"/>；③ 车道票的 <see cref="WorkTicket.FreshnessDeadline"/>
    /// （排队已超这个时长的票即使执行也只会交付过时内容，由车道判丢弃）。</para>
    /// </summary>
    private const int ComposeExecutionMs = 10_000;

    // 代次单源（K1）：本渲染器实例的工作身份权威；代次只能由它发号。
    private readonly Modules.Frameworks.WorkIdentity.WorkIdentityAuthority _workIdentity = new();

    /// <summary>
    /// 同窗口合成票**串行提交闸**（唯一）：上一张票未落地前不投新票。
    /// <para>作用不是限流，而是语义：并发 beat 各自投一张同键票时，后一张会把前一张顶成 Superseded，
    /// 而前一张的调用方只看到「没合成」—— 合成因此可以永远不发生（实测 composeMs=0 持续整个运行）。
    /// 加闸后新 beat 只能等待，票不再互相取代；闸只包「提交 + 等待结果」，不含聚拢。</para>
    /// </summary>
    private readonly SemaphoreSlim _composeSubmitGate = new(1, 1);

    /// <summary>超预算码（**唯一定义处**；归因表按码分列，见 <see cref="DeadlineUnchanged"/>）。</summary>
    internal const string DeadlineExceededReason = "deadline-exceeded";

    /// <summary>
    /// 「本拍无采集输入」的判据码（**唯一定义处**）。
    /// <para>命名纪律：这是采集缺席，不是窗口不可用。窗口是否存在的判据在本工程**不存在**
    /// （没有一处检测 HWND/DC/可见性），因此不得再借用 <c>surface-window-unavailable</c>
    /// 这个名字——借用会让「UI 线程没轮到」冒充「窗口不存在」。</para>
    /// <para>后缀只能是 <see cref="SurfaceCaptureAbsence"/> 成员的机械 token（见
    /// <see cref="SurfaceCaptureAbsenceTokens.ToToken"/>），调用方无法拼出第三种写法。</para>
    /// </summary>
    internal const string CaptureInputAbsentCode = "surface-capture-input-absent";

    /// <summary>外部取消码（**唯一定义处**）：不构成帧源缺失证据，不得计入降级分子。</summary>
    internal const string CanceledReason = "canceled";

    /// <summary>
    /// 迟到交付的落后上限（单位：拍）。**依据**：拍长 = <c>tickMs=1000</c>（实测 `surface.frame.host_ready`），
    /// 3 拍 ≈ 3s，与本日志实测单帧下界 3.28s 同量级 —— 允许屏幕内容落后约「一帧的时长」；
    /// 再大就等于用旧内容长期占屏，观感与内存都不划算。
    /// 到达上限后丢弃该帧并清零刻度，使落后不会无限累积（丢弃一帧即重新对齐）。
    /// </summary>
    internal const int MaxLateDeliveries = 3;

    /// <summary>累计「超预算但仍交付（迟到帧）」次数（方案 A 的收益证据）。</summary>
    public long LateDelivered => Interlocked.Read(ref _lateDelivered);

    /// <summary>累计「因超过落后上限被丢弃」次数（方案 A 的熔断边界证据）。</summary>
    public long LateDroppedByCap => Interlocked.Read(ref _lateDroppedByCap);

    private static int ReadGatherDeadlineMs()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_FRAME_DEADLINE_MS");
        if (string.IsNullOrEmpty(raw)) return 200;
        return int.TryParse(raw, out var value) ? Math.Max(0, value) : 200;
    }

    /// <summary>
    /// 本渲染器被真正调用的次数（拍序号）。宿主据此判定「本拍是否真的走过渲染」：
    /// 服务层在渲染前早退（重复拍/版本单源）时，本拍的 <see cref="LastGatherLate"/> 等事实
    /// 仍是上一拍留下的，**不得**被当作本拍事实读取。
    /// </summary>
    public long RenderSerial => Interlocked.Read(ref _renderSerial);

    private long _renderSerial;

    /// <summary>本拍聚拢耗时（毫秒）。**null = 本拍未执行聚拢**（不是 0 ms）——0 只表示「执行过且耗时 0」，
    /// 两者在观测面必须可区分（<c>axioms:Type.VisibleValue</c>：NotApplicable ≠ Known(0)）。
    /// 本拍开始时统一复位为 null。
    /// </summary>
    public double? LastGatherMs { get; private set; }

    /// <summary>
    /// 本拍聚拢是否**越界但继续**（迟到聚拢通道）。判据：聚拢预算已越界且外部未取消，
    /// 且聚拢结果已经产出（本方法在读到它之后才置位）。
    /// <para>它与 <see cref="LastGatherOverrunMs"/> 一起构成「这次是迟到交付而不是丢弃」的结构事实：
    /// <c>LastGatherLate=true</c> ∧ 本拍 <c>Delivered=true</c>（契约字段）即为迟到交付；
    /// 若为 <c>true</c> 且 <c>Delivered=false</c>，说明迟到聚拢没有产出新内容（不是被丢弃）。</para>
    /// </summary>
    public bool LastGatherLate { get; private set; }

    /// <summary>本拍聚拢越界量（毫秒）。**null = 本拍未越界**（不是 0 ms 越界）。</summary>
    public double? LastGatherOverrunMs { get; private set; }

    /// <summary>本拍 surface 计划的实际构建次数（证据：正常恒为 1；&gt;1 = 帧内缓存被绕过）。</summary>
    public int LastPlanBuilds { get; private set; }

    /// <summary>本拍合成耗时（毫秒）。**null = 本拍未完成合成**（不是 0 ms）。</summary>
    public double? LastComposeMs { get; private set; }

    /// <summary>本拍产出耗时（毫秒）。**null = 本拍未执行产物打包**（不是 0 ms）。</summary>
    public double? LastEmitMs { get; private set; }

    /// <summary>本拍快照代次。**null = 本拍未完成合成**（代次从 1 起，0 不作哨兵）。</summary>
    public long? LastGeneration { get; private set; }

    /// <summary>
    /// 本拍是否真的完成了合成。**替代「LastGeneration 有值」当本拍判据**：代次是「最近一拍的」，不清空，
    /// 用它判「本拍跑过」会把上一拍的账冒充本拍。
    /// </summary>
    public bool LastComposedThisBeat { get; private set; }

    /// <summary>
    /// 本拍相位账（低频出口的**唯一取数口**）：九相位「跑了 / 没跑 + 为什么」。
    /// <para>只有本拍真的合成过才投影泵的报告——否则取到的是上一拍的账，会把「本拍没跑」读成「本拍跑了」。
    /// 未合成时投影中止登记（九行 <see cref="FramePhaseStatus.NotRun"/> + 原因），两种来源同一 schema。</para>
    /// </summary>
    public (string Source, long FrameIndex, string Abort, bool? WithinBudget, IReadOnlyList<PhaseReport> Rows)
        ReadPhaseAccount()
        => SurfaceFramePhaseAccount.Read(
            SlotKey,
            LastComposedThisBeat ? Share.SurfacePaint.Engine.SurfaceEngineFramePump.LastFrameReport : null);

    /// <summary>
    /// 本拍合成所在的托管线程 id（**在工作体内部取**）。与 <c>UiThreadId</c> 对照即「合成是否已离开 UI 线程」的结构事实。
    /// </summary>
    public int LastComposeThreadId { get; private set; }

    /// <summary>
    /// 最近一拍实测的采集**阻塞墙钟**（毫秒）：自投递起到采集入口返回为止，refresh 线程被采集按住的时长。
    /// <para>成功与放弃两路同义（放弃态也不例外）；它不是「纯排队」——纯排队只有成功态可测，
    /// 由 <see cref="MarshalResult.WaitMs"/> 承载，两者不同量纲、不得互相替代。</para>
    /// </summary>
    public double LastCaptureBlockedMs => Interlocked.Read(ref _lastCaptureBlockedMicros) / 1000.0;

    private long _captureBlockedMicros;
    private long _lastCaptureBlockedMicros;

    /// <summary>
    /// 宿主上报**实测**的采集阻塞墙钟。只接受实测值，累计到本拍账上，gather 结束后一次性消费
    /// （<see cref="Interlocked.Exchange(ref long, long)"/> 清零），避免跨拍串账。
    /// </summary>
    public void ReportCaptureBlocked(double measuredMs)
    {
        if (measuredMs <= 0) return;
        Interlocked.Add(ref _captureBlockedMicros, (long)Math.Round(measuredMs * 1000.0));
    }

    /// <summary>本拍帧内卡片数。**null = 本拍未完成合成**（0 是合法空集，不得与「未合成」同形）。</summary>
    public int? LastCards { get; private set; }

    /// <summary>
    /// 宿主事实的**唯一发射闸**：签名（全部结论字段）变化必发；签名不变时按窗口限频。
    /// <para>为什么不是「每拍一条」：宿主事实是诊断期的**状态**，不是事件——同形重复不携带信息，
    /// 而 10Hz 逐拍记录会把同一段降级刷成数百行（2026-12-03 实测 60s ≈ 600 条 / ≈420KB）。</para>
    /// </summary>
    private const int HostFactsMinIntervalMs = 10_000;

    /// <summary>发射状态（按槽分桶：多槽/多窗口交替时不得互相踢成「签名变化」而每拍都发）。</summary>
    private sealed class HostFactsEmission
    {
        internal string Signature = string.Empty;
        internal long AtMs;
    }

    /// <summary>受控桶上限（有界：超限整表清空，仅重置限频起点，不丢事实）。</summary>
    private const int HostFactsEmissionCapacity = 256;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HostFactsEmission> HostFactsEmissions =
        new(StringComparer.Ordinal);

    private static bool ShouldEmitHostFacts(string slotKey, string signature)
    {
        if (HostFactsEmissions.Count >= HostFactsEmissionCapacity) HostFactsEmissions.Clear();

        var entry = HostFactsEmissions.GetOrAdd(slotKey, static _ => new HostFactsEmission());
        var now = Environment.TickCount64;
        lock (entry)
        {
            if (!string.Equals(signature, entry.Signature, StringComparison.Ordinal))
            {
                entry.Signature = signature;
                entry.AtMs = now;
                return true;
            }

            if (now - entry.AtMs < HostFactsMinIntervalMs) return false;
            entry.AtMs = now;
            return true;
        }
    }

    /// <summary>
    /// 每槽每帧输出一条宿主事实结论（诊断期可观测面）。
    /// <para>字段分两段：前半是**输入事实**（每个字段的值/来源层，未声明显式写 undeclared），
    /// 后半是**判定结果**（档位/原因/各光学系数是否激活）。两段同列才能区分
    /// 「事实没写进来」与「写进来了但选层被扣档」——只报档位会把两种断点混成一类。</para>
    /// </summary>
    private void LogHostFacts(
        string? carrier, SurfaceHostFactsSnapshot host, SurfaceRenderFacts facts)
    {
        var spec = facts.Glass.Spec;
        var declared = host.Declared is { IsDeclared: true } d ? d.Text : "undeclared/none";
        var look = host.Look.IsDeclared
            ? host.Look.HighestTier + "/declared"
            : "undeclared";
        var composition = host.Composition.Mode + "/" + host.Composition.MaxTier;
        var admission = host.Admission.ToString();
        var carrierText = string.IsNullOrEmpty(carrier) ? "-" : carrier;
        var tier = spec.Tier.ToString();

        // 发射闸（唯一）：签名含**全部结论字段**（不只是六个输入），因此降级/档位/光学项任何变化都必发；
        // 签名不变时按窗口限频（10s），把稳态 10Hz 的逐拍详情压到 0.1Hz。
        // 旧实现把「输入六元组」单独打一条 .ready（一次/进程）+ 详情行无闸直发：同一事实两套消息，
        // 且详情行是 Warning 级 —— 稳态降级事实会把真正的告警淹掉。
        var signature = string.Join("|",
            carrierText, declared, look, composition, admission, tier,
            facts.Glass.Reason, spec.BlurSigma, spec.RefractStrength, spec.Dispersion,
            spec.EffectActive(SurfaceGlassFeature.Blur), spec.EffectActive(SurfaceGlassFeature.Refract),
            string.Join(",", facts.Degradations));
        if (!ShouldEmitHostFacts(SlotKey, signature)) return;

        var layers = "composition=" + host.LayerOf(SurfaceHostFactField.Composition)
            + ";backdrop=" + host.LayerOf(SurfaceHostFactField.Backdrop)
            + ";budget=" + host.LayerOf(SurfaceHostFactField.Budget)
            + ";declared=" + host.LayerOf(SurfaceHostFactField.Declared)
            + ";look=" + host.LayerOf(SurfaceHostFactField.Look)
            + ";admission=" + host.LayerOf(SurfaceHostFactField.Admission);

        Share.SurfacePaint.Compat.SurfaceCompatLog.Log("surface.frame.host_facts", new
        {
            slot = SlotKey,
            carrier = carrierText,
            view = "-",
            declared,
            look,
            composition,
            admission,
            budget = host.BudgetDeclared ? "declared" : "undeclared",
            layers,
            tier,
            reason = facts.Glass.Reason,
            blur = spec.BlurSigma,
            refract = spec.RefractStrength,
            dispersion = spec.Dispersion,
            blurActive = spec.EffectActive(SurfaceGlassFeature.Blur),
            refractActive = spec.EffectActive(SurfaceGlassFeature.Refract),
            degradations = string.Join(",", facts.Degradations),
        });
    }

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
                CaptureForGather,
                _inputs.LastUsable,
                _pointerSource,
                host,
                _facts);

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
        // 只记类型会把「缺哪个产物 / 哪个上下文不匹配」丢掉，排障时无法定位断点；
        // 消息本身是结构化失败原因（聚合闭包会列出缺失的 need），随行落盘。
        Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
            "surface-frame-module-unavailable",
            new { slug = SlotKey, reason, exception = exception is null ? string.Empty : exception.GetType().Name + ": " + exception.Message });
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
            // 拍边界：输入账本的**唯一清理时机**（本拍尝试归零；上一拍可用输入不受影响）。
            _inputs.BeginBeat();
            Interlocked.Increment(ref _renderSerial);
            var timing = SurfaceFrameTiming.Enabled;
            // 每拍复位本拍事实（**与计时开关无关**）：本拍没执行的段必须是 null，不得沿用上一拍的数值。
            // 计时关闭时也复位——否则「关掉计时」会把上一拍的真实耗时冒充成本拍测量。
            LastGatherMs = null;
            LastGatherLate = false;
            LastGatherOverrunMs = null;
            LastComposeMs = null;
            LastEmitMs = null;
            LastGeneration = null;
            LastCards = null;
            LastComposeThreadId = 0;
            LastComposedThisBeat = false;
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
            // U-1 聚拢相位预算：`DeadlineScope` 是**判据**不是中断（不建定时器、不取消工作），
            // 「超界后怎么处置」由本方法裁决，分三种：
            //   ① 外部取消（关窗/让位）⇒ 早退，归因 canceled:gather（不计入降级分子）；
            //   ② 超界但聚拢**已经完成** ⇒ 迟到聚拢通道：不丢弃已付成本的输入，继续合成/交付，
            //      并在本拍事实记 LastGatherLate（可判定：gatherLate=true ∧ delivered=true = 迟到交付）；
            //   ③ 未超界 ⇒ 正常路径。
            // 近因（首帧实测）：聚拢已经拿到 stages，200ms 预算在它完成之前就到期；原实现把这份**已完成**
            // 的结果直接丢弃，而 compose 有迟到交付通道、gather 没有 —— 同一种「已完成但迟到」两套处置。
            // 证据冻结：聚拢段结束即 Dispose 本作用域，避免作用域覆盖 compose/emit（把它们的耗时算成 :gather 越界）；
            // using 尾部的 Dispose 因 _reported 幂等，不会二次记账。
            using var deadlineScope = DeadlineScope.Begin("gather", GatherDeadlineMs, ct);
            var stages = await session.RunAsync(request.Scopes, ct).ConfigureAwait(false);

            // 采集阻塞墙钟（宿主实测）：**不计入**本拍预算——按实测毫秒等额追补，只追补已实际发生的阻塞；
            // DeadlineScope.Extend 自带「只增不减 / 累计 ≤ 初始预算 50% / 过期不复活」三条硬约束。
            var captureBlockedMicros = Interlocked.Exchange(ref _captureBlockedMicros, 0);
            if (captureBlockedMicros > 0)
            {
                Interlocked.Exchange(ref _lastCaptureBlockedMicros, captureBlockedMicros);
                deadlineScope.Extend((int)Math.Round(captureBlockedMicros / 1000.0));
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

            // 「本拍是否合成过」在本拍此处**一次性**取值：Expired / Canceled / OverrunMs 都是同一时刻的
            // 工作时间事实，分多处（判据、早退、迟到通道、归因码）各读一次会得到不同瞬间的四份判定。
            var gatherCanceled = deadlineScope.Canceled;
            var gatherLate = !gatherCanceled && deadlineScope.Expired;
            LastGatherLate = gatherLate;
            LastGatherOverrunMs = gatherLate ? deadlineScope.OverrunMs : null;
            deadlineScope.Dispose(); // 冻结 :gather 段越界证据（只覆盖聚拢段）
            if (gatherCanceled)
            {
                // 外部取消：继续只会合成一帧没人要的结果；显式归因后早退（不是静默出口）。
                return DeadlineUnchanged(CanceledReason, deadlineScope.Phase);
            }
            SurfacePlanBundle? plan = null;
            SurfaceDecorBundle? decor = null;
            SurfaceLightFrame? lightFrame = null;
            SurfacePointerState pointer = SurfacePointerState.Unavailable;
            SurfaceViewport viewport = SurfaceViewport.Empty;

            foreach (var stage in stages)
            {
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
                if (stage.Values.TryGetValue("surface-viewport", out var viewportValue) && viewportValue is SurfaceViewport stageViewport)
                    viewport = stageViewport;
            }

            // 本拍输入的唯一读取点：账本按「本拍产出 ⇒ 用它；本拍缺席且该缺席允许沿用 ⇒ 沿用上一拍可用输入；
            // 其余缺席 ⇒ 显式原因」裁决。清理 / 回写 / 读取三个时机都在 SurfaceCaptureInputLedger 内，
            // 因此「先清空、再发现拿不到、于是回写成空」这条自证循环在结构上不存在。
            var beat = _inputs.Resolve();
            var input = beat.Input;
            if (input is null)
            {
                // 本拍无采集输入：这是**采集缺席**，不是「窗口不可用」——本方法从未检测过窗口存在性
                // （HWND/DC/可见性），借用窗口名会把「UI 线程没轮到 / 采不到卡」记成「窗口不存在」。
                var absence = beat.Absence;
                var absentCode = CaptureInputAbsentCode + ":" + absence.ToToken();

                // 出口自己留账：九相位、合成、桥、段池整段未执行，泵根本不会结账（FrameReport 不存在）。
                // 没有这一行，「什么都没做」与「本拍不存在」在账上不可区分（AX.NoSilentOutlet）。
                SurfaceFramePhaseAccount.NoteAborted(
                    SlotKey,
                    CaptureInputAbsentCode,
                    "reason=" + absence.ToToken() + ";compose=not-entered");

                return new RefreshArtifact(
                    Payload: null,
                    Outcome: RefreshOutcome.Blocked,
                    Fingerprint: absentCode);
            }

            if (!viewport.IsValid) viewport = input.Viewport;
            if (pointer.Equals(default(SurfacePointerState))) pointer = input.Pointer;

            var light = ResolveLight(lightFrame, viewport, pointer, input.Light);
            // 事实读取必须带**窗口身份**：载体 = 本帧计划载体（= 宿主实际载体，
            // 与装配期 SkinAppearanceInstaller / 采集期 SkinDecorator 的登记键同源）；
            // 视图 = 该载体的默认声明视图（WinForms 的事实域是整窗，不按表面视图键拆分）。
            // 寻址唯一入口 = SurfaceFactReader（含「载体别名读空 ⇒ 显式回落默认键」）。
            var factKey = SurfaceFactKey.Of(plan?.Carrier, SurfaceHostFacts.DefaultView);
            var hostFacts = SurfaceFactReader.Read(_facts, factKey, out var carrierFallback);

            var facts = SurfaceRenderFactsReader.Read(input.Backdrop, hostFacts);
            if (carrierFallback is not null)
            {
                var degradations = new List<string>(facts.Degradations.Count + 1);
                degradations.AddRange(facts.Degradations);
                degradations.Add(carrierFallback);
                facts = facts with { Degradations = degradations };
            }

            // 每槽每帧一条宿主事实结论：把「读了哪个键、每个字段有没有值、值从哪层来、最终被判成什么规格」
            // 压成一行。没有这一行，「glass-undeclared」到底是装配没写、键不匹配还是被降级，
            // 在运行时日志里不可区分（只能靠读代码猜）。
            LogHostFacts(factKey.Carrier, hostFacts, facts);

            // 单帧单事实：能力/预算也从同一份合并快照投递（不再取聚拢域的基础层同名值）。
            // 合成侧因此只看到一个事实源；聚拢域仍产出自己的三域供其它取数面使用。
            var gather = new SurfaceGatherFrame(
                plan ?? SurfacePlanBundle.Empty,
                decor ?? SurfaceDecorBundle.Empty,
                light,
                pointer,
                hostFacts.Budget,
                facts,
                hostFacts.Composition,
                viewport);

            // 迟到交付后的「让一拍」不再由渲染器私自决定：本拍照常把聚拢结果送进合成器，
            // 由唯一判据 SurfaceComposeNecessityCriterion（经 SurfaceFrameComposer.TrySkipUnchanged）裁决——
            // 判据说必须合成 ⇒ 当拍合成（脏源不丢）；说输入等价 ⇒ 合成器返回等价跳过快照、指纹等于上一完整合成，
            // 本拍因此不交付新像素（等价于延一拍），而「等价」由判据给出，不是这一行擅自丢弃聚拢结果。

            var composeStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
            failStage = SurfaceDegradationStage.Compose;
            failSubject = input.WindowId;

            // 合成相位独立预算：不再复用聚拢的 200ms（那会把每拍都判死），也不另写一个手写数值
            // —— 与车道 ExecutionDeadline 同一常量，掐断时归因 deadline-exceeded:compose。
            using var composeDeadlineScope = DeadlineScope.Begin("compose", ComposeExecutionMs, ct);
            var composeDeadline = composeDeadlineScope;
            // 预算刚开 ⇒ 不可能已耗尽，此处的 Expired 只可能是外部取消：直接读 Canceled，不读派生量。
            if (composeDeadline.Canceled)
            {
                // 关窗/换帧不再发起合成，归因 canceled:compose（不是 deadline-exceeded）。超时仍由车道 ExecutionDeadline 裁决。
                return DeadlineUnchanged(CanceledReason, composeDeadline.Phase);
            }

            var composeLane = ComposeLaneDisabled ? null : ThreadingBridge.Orchestration?.Lane(ThreadLane.Compose);
            var composeThreadId = 0;
            SurfaceFrameSnapshot snapshot;
            if (composeLane is { IsInline: false } lane)
            {
                var composedOnLane = await ComposeOnLaneAsync(lane, input, gather, composeDeadline, ct).ConfigureAwait(false);
                if (composedOnLane.Snapshot is null)
                {
                    // Superseded/Dropped/TimedOut/Cancelled（含队列拒绝）= 本拍不出帧，**不是错误**：
                    // 上一帧仍在屏上，沿用未变化语义；升成 Failed 会触发调度层重试风暴。
                    // 但「本拍没合成」本身必须可见：ComposeOnLaneAsync 已经在出口处落
                    // frame.pipeline.compose.abandoned + 健康分出口账（见 AbandonComposition）。
                    // 本拍未合成 ⇒ 「线程/代次/卡数」保持本拍复位后的无值态（逐拍复位在方法首部），
                    // 读侧不会把上一拍的线程/代次当成本拍事实。
                    //
                    // 例外：车道 token 被取消（外层 ct 未取消）是 ComposeOnLaneAsync 里**另一条**出口，
                    // 它没有 WorkResult 可分账，必须由该出口自己落账（见 AbandonComposition）；
                    // 这里把它投影成 Skipped（显式结论），不得与「正常空转 Unchanged」同形——
                    // 否则失败拍在 timing/health 行上读起来和空闲拍完全一样（AX.NoSilentOutlet）。
                    return composedOnLane.LaneCanceled
                        ? RefreshArtifact.Skipped(_lastFingerprint ?? "compose-lane-canceled")
                        : RefreshArtifact.Unchanged(_lastFingerprint ?? "compose-not-run", "0");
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

            // 相位账由泵在 Compose 内部结账：**合成真的跑过**即算本拍结账（与「有没有产出新内容」无关）。
            // 判据不能用 LastGeneration（它只在新内容成立时赋值，会把「跑了但输入等价」错误读成「没跑」）。
            LastComposedThisBeat = true;
            SurfaceFramePhaseAccount.NotePumped(SlotKey);

            // 「输入等价」的跳过快照不携带任何新像素（HasContent=false，见 SurfaceFrameSnapshot）：
            // 它把本拍归入「未合成」，绝不能进入交付 —— 空帧铺上去会把整窗擦成页底（G9）。
            // 交付资格的唯一判据 = 有内容，与「本拍是否新合成」同源，不再靠指纹偶然相等兜住。
            if (!snapshot.HasContent)
            {
                return RefreshArtifact.Unchanged(_lastFingerprint ?? snapshot.Fingerprint, "0");
            }

            // 身份事实（线程 / 代次 / 卡数）与计时刻度**分账**：前两者不是耗时，计时关闭时也必须发布，
            // 否则 compose.thread 这类身份证据会随计时开关一起消失（把「关掉计时」变成「关掉观测」）。
            // 逐拍复位保证读侧看到的永远是本拍值（不会取到上一拍的线程/代次）。
            LastComposeThreadId = composeThreadId;
            LastGeneration = snapshot.Generation;
            LastCards = snapshot.Cards.Count;
            if (timing)
            {
                // 三元组同一拍一起发布：threadId / composeMs / generation 必须指向同一次合成，
                // 否则诊断会读到「线程取自 A 拍、耗时取自 B 拍」的假配对（例如合成抛异常时只有 threadId 被更新）。
                LastComposeMs = SurfaceFrameTiming.ElapsedMs(composeStarted);
            }

            // 方案 A（超预算不再一律丢弃）：判据改为**合成相位**预算（聚拢超界已在上面单独掐断并归因 :gather）。
            // ① 迟到帧**仍要过指纹判定** —— 与上一帧相同就没有新内容可交付，按未变化处理；
            // ② 有差异且未到落后上限 ⇒ 交付这一帧（它比屏上那帧新）；下一拍是否合成仍由唯一判据裁决，
            //    渲染器不再持有「让一拍」开关（那会绕过判据并丢弃当拍聚拢结果）。
            // ③ 到上限 / 外部取消 ⇒ 仍然丢弃（避免无限落后、避免关窗时交付旧帧）。
            // 同一事实一次取值：Expired / Canceled 在三个出口（迟到通道/落后上限/未变化）分别重读，
            // 会得到不同瞬间的判定（判据、早退、归因码各说各话）。本拍只问一次。
            var composeCanceled = composeDeadline.Canceled;
            var composeExpired = composeDeadline.Expired;
            if (composeExpired)
            {
                var lateFingerprint = snapshot.Fingerprint;
                var sameAsLast = string.Equals(_lastFingerprint, lateFingerprint, StringComparison.Ordinal);
                if (!sameAsLast && !composeCanceled)
                {
                    if (_lateStreak >= MaxLateDeliveries)
                    {
                        // 超落后上限：丢弃并清零刻度，下一次迟到从 0 重新计数 ⇒ 落后有界。
                        _lateStreak = 0;
                        Interlocked.Increment(ref _lateDroppedByCap);
                        snapshot.ReleaseFrames();
                        return DeadlineUnchanged(DeadlineExceededReason, composeDeadline.Phase);
                    }

                    _lateStreak++;
                    Interlocked.Increment(ref _lateDelivered);
                    // 落到下面的出帧路径：迟到帧照常 Emit。
                }
                else
                {
                    // 未变化（无可交付的新内容）或外部取消：沿用旧归因，不交付。
                    snapshot.ReleaseFrames();
                    return DeadlineUnchanged(
                        composeCanceled ? CanceledReason : DeadlineExceededReason,
                        composeDeadline.Phase);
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
                Interlocked.Increment(ref _fingerprintSameBeats);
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
            // 异常拍不保留「半截测量」：这些段要么没跑完、要么跑完了但整拍失败，数值不可当作分段证据。
            LastGatherMs = null;
            LastComposeMs = null;
            LastEmitMs = null;
            LastGeneration = null;
            LastCards = null;
            LastComposeThreadId = 0;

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

            // 同（槽|阶段|主体|重试类）的失败在窗口内只落首发：重复不是新事实，但条数不丢——
            // 窗口到期落 .repeat 并带 count（与 surface.frame.degraded 的 first/repeat 同形）。
            var failureSubject = SlotKey + "|" + failure.Stage + "|" + failure.Subject + "|" + failure.RetryClass;
            var errorText = DescribeFailureChain(ex);
            if (Share.SurfacePaint.Compat.SurfaceLogEmission.ShouldEmit(
                    "surface.refresh.failed",
                    Share.SurfacePaint.Compat.SurfaceLogEmission.RefreshFailedRepeatMs,
                    failureSubject))
            {
                var folded = Share.SurfacePaint.Compat.SurfaceLogEmission.ConsumeSuppressed(
                    "surface.refresh.failed", failureSubject);
                if (folded > 0)
                {
                    Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
                        "surface.refresh.failed.repeat", new
                        {
                            slot = SlotKey,
                            error = errorText,
                            stage = failure.Stage,
                            scope = failure.Scope,
                            subject = failure.Subject,
                            retryClass = failure.RetryClass.ToString(),
                            fatalToDevice = failure.FatalToDevice,
                            count = folded + 1,
                        });
                }
                else
                {
                    Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
                        "surface.refresh.failed", new
                        {
                            slot = SlotKey,
                            error = errorText,
                            stage = failure.Stage,
                            scope = failure.Scope,
                            subject = failure.Subject,
                            retryClass = failure.RetryClass.ToString(),
                            fatalToDevice = failure.FatalToDevice,
                        });
                }
            }
            return RefreshArtifact.Failed(degradation.Code.Text, failure);
        }
    }

    /// <summary>
    /// 在 Compose 车道上执行一次合成；返回 null ⇒ 本拍未产出帧（被取代/丢弃/超时/取消/队列拒绝）。
    /// <para>票据结构事实：<c>CoalesceKey=WindowId</c>（同窗口的排队票可被更新代际合并）、
    /// <c>FreshnessDeadline=ComposeExecutionMs</c>（排队超过合成预算的票只交付过时内容 ⇒ 车道判丢弃）、
    /// <c>ExecutionDeadline=ComposeExecutionMs</c>（悬挂护栏）、<c>AllowDrop=true</c>（帧可丢）。
    /// 三者同源（<see cref="ComposeExecutionMs"/>），不再拿聚拢预算 200ms 当新鲜期。</para>
    /// <para><b>同窗口串行提交</b>：上一张票未落地前不投新票 —— 新 beat 在闸上**合并等待**，
    /// 而不是发一张新票把在算的票顶成 Superseded。这样「票永远被下一拍顶掉」在结构上不可发生
    /// （配合车道「执行中的票不在取代扫描面」）。</para>
    /// <para><b>闸等待有界</b>：上界 = 本拍合成预算的剩余（<see cref="DeadlineScope.Remaining"/>，单一预算源），
    /// 不新建定时器/取消源。等不到 ⇒ 本拍显式归因为「未出帧」（健康分账 + 降级行），不无界按住刷新线程。</para>
    /// <para><c>LastComposeThreadId</c> 必须在此工作体内取：调用方线程 id 无法证明合成线程。</para>
    /// </summary>
    private async Task<(SurfaceFrameSnapshot? Snapshot, int ComposeThreadId, bool LaneCanceled)> ComposeOnLaneAsync(
        IWorkLane lane, SurfaceFrameInput input, SurfaceGatherFrame gather, DeadlineScope composeBudget, CancellationToken ct)
    {
        if (!await _composeSubmitGate.WaitAsync(composeBudget.Remaining, ct).ConfigureAwait(false))
        {
            // 闸等待超界 = 「本拍没有提交」：与合成相位超预算同一出口（同一事实：合成预算耗尽，本拍无帧）。
            SurfaceFrameHealth.RecordComposeExit(WorkOutcome.TimedOut, 0);
            WriteDeadlineReason(DeadlineExceededReason, composeBudget.Phase);
            return (null, 0, false);
        }

        try
        {
            var windowId = input.WindowId;
            // 阶段限定键：上屏合成有自己的命名空间，禁与帧合成共用裸 windowId
            // （否则车道 latest 把上游新票判成 R-DUPLICATE，2026-12-03 复发根因 R1）。
            var workKey = SurfaceWorkKey.Frame(windowId);
            using var lease = _workIdentity.Acquire(workKey);
            var ticket = new WorkTicket(
                Id: "surface.compose:frame:" + windowId,
                Purpose: "surface.frame.compose",
                Lane: ThreadLane.Compose,
                Affinity: WorkAffinity.Background,
                Cost: WorkCost.High,
                CoalesceKey: SurfaceWorkKey.Text(workKey),
                Generation: lease.Generation,
                FreshnessDeadline: TimeSpan.FromMilliseconds(ComposeExecutionMs),
                ExecutionDeadline: TimeSpan.FromMilliseconds(ComposeExecutionMs),
                AllowDrop: true,
                CorrelationId: SlotKey,
                Key: workKey);

            // 产物交接：车道判 TimedOut 时**不等**工作体，产物可能晚到 ⇒ 由本对象唯一决定谁负责 ReleaseFrames。
            var handoff = new ComposeHandoff();
            Exception? fault = null;
            var composeThreadId = 0;

            var result = await lane.RunAsync(ticket, laneToken =>
            {
                // 只取到工作体局部：与 composeMs/LastGeneration 同一拍一起发布（避免「异常拍」只更新线程 id）。
                composeThreadId = Environment.CurrentManagedThreadId;
                try
                {
                    var produced = _composer.Compose(input, gather, laneToken);
                    // 交接点：返回 false ⇒ 调用方已放弃，本工作体是唯一所有者，必须立即归还。
                    if (!handoff.Publish(produced)) produced.ReleaseFrames();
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
                // 外部取消（关窗/让位）照旧上抛；预算导致的取消归入「本拍不出帧」——
                // 但**不得裸返回**：这是 `:453-463` 注释承诺之外的第三条出口，原先既不落
                // frame.pipeline.compose.abandoned，也不进健康分账（AX.NoSilentOutlet）。
                // 三条放弃出口只交事实（票面 + 异常），是否结算、记哪个 outcome、怎么写健康面由 AbandonComposition 决定。
                if (failure is OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                    AbandonComposition(handoff, lane, result, windowId, failure);
                    return (null, 0, true);
                }

                AbandonComposition(handoff, lane, result, windowId, failure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            if (!result.Succeeded)
            {
                // 取代/丢弃/拒绝/超时/取消：本拍不交付。**晚到产物**由交接对象归还（车道不等工作体，
                // 原先 `composed?.ReleaseFrames()` 此刻恒为 null ⇒ 整帧位图无人释放）。
                AbandonComposition(handoff, lane, result, windowId, fault: null);
                return (null, 0, false);
            }

            return (handoff.Claim(), composeThreadId, false);
        }
        finally
        {
            _composeSubmitGate.Release();
        }
    }

    /// <summary>
    /// 合成票的产物交接（**唯一所有权转移点**）：车道判 <c>TimedOut</c>/<c>Cancelled</c> 时不等工作体，
    /// 工作体可能在调用方返回之后才产出快照；没有这个二值事实就没人知道该由谁 <c>ReleaseFrames</c>。
    /// <para>语义：<see cref="Publish"/> 返回 false ⇒ 调用方已放弃，发布者必须自行释放；
    /// <see cref="Claim"/> 取走成功产物；<see cref="Abandon"/> 放弃并把已发布/未来发布的产物全部释放。</para>
    /// </summary>
    private sealed class ComposeHandoff
    {
        private readonly object _gate = new();
        private SurfaceFrameSnapshot? _pending;
        private bool _abandoned;

        public bool Publish(SurfaceFrameSnapshot snapshot)
        {
            lock (_gate)
            {
                if (_abandoned) return false;
                _pending = snapshot;
                return true;
            }
        }

        public SurfaceFrameSnapshot? Claim()
        {
            lock (_gate)
            {
                _abandoned = true;
                var taken = _pending;
                _pending = null;
                return taken;
            }
        }

        public void Abandon()
        {
            SurfaceFrameSnapshot? orphan;
            lock (_gate)
            {
                _abandoned = true;
                orphan = _pending;
                _pending = null;
            }

            orphan?.ReleaseFrames();
        }
    }

    /// <summary>
    /// 合成票放弃的**唯一判定点与唯一写点**（改前：<c>RecordComposeAbandoned</c> /
    /// <c>RecordComposeCanceled</c> 两个记录器 + 三处 <see cref="ComposeHandoff.Abandon"/> 各自为政）。
    /// <list type="bullet">
    /// <item>产物所有权归还（晚到产物由交接对象释放）——只在这里调用 <see cref="ComposeHandoff.Abandon"/>。</item>
    /// <item>健康面分账（<see cref="SurfaceFrameHealth.RecordComposeExit"/>）。</item>
    /// <item><c>frame.pipeline.compose.abandoned</c> 行（逐票；车道累计 Superseded/Dropped/Rejected 的唯一消费者）。</item>
    /// </list>
    /// <para>调用方只交事实：票面（<see cref="WorkResult"/>）、失败异常（可空）、窗口键。
    /// 「算不算放弃、按哪个 outcome 记账、原因码取谁」全部在这里从事实派生，不接收布尔口径。</para>
    /// <para><b>异常上抛（非取消）不结算</b>：本拍由调用方的故障通道处理，把它记成车道丢弃会让归因反向，
    /// 因此这里只归还产物。取消/未成功的票照常结算，原因码**读票面**（不得写死 <c>canceled</c>）：
    /// 车道生命周期停止（<c>R-LANE-STOPPED</c>）与「被新拍取代」是两件事。</para>
    /// </summary>
    private void AbandonComposition(
        ComposeHandoff handoff, IWorkLane lane, WorkResult result, string windowId, Exception? fault)
    {
        handoff.Abandon();

        // 故障（非取消）走调用方通道；此处不制造「放弃」账（否则异常拍会被读成车道丢弃/故障）。
        if (fault is not null && fault is not OperationCanceledException) return;

        var snapshot = lane.Snapshot();
        var canceled = fault is OperationCanceledException;
        var outcome = canceled ? WorkOutcome.Cancelled : result.Outcome;
        // 取消路径的票面 Reason 常为 None ⇒ 用 CanceledReason；其余一律读票面的原因码。
        var reasonCode = result.Reason == WorkReasonCode.None ? CanceledReason : result.Reason.ToCode();

        SurfaceFrameHealth.RecordComposeExit(outcome, result.QueueMs);
        Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
            "frame.pipeline.compose.abandoned",
            new
            {
                window = windowId,
                outcome = outcome.ToString(),
                reason = reasonCode,
                generation = result.Generation,
                queueMs = (int)Math.Round(result.QueueMs),
                runMs = (int)Math.Round(result.RunMs),
                superseded = snapshot.Superseded,
                dropped = snapshot.Dropped,
                rejected = snapshot.Rejected,
                error = fault?.GetType().Name ?? result.Error ?? string.Empty,
            });
    }

    /// <summary>本拍不出帧（外部取消 / 合成超预算）：上一帧仍在屏上，显式记账并返回 Unchanged。</summary>
    /// <remarks>
    /// 归因分两码（<c>码:相位</c>），**相位来自 <see cref="DeadlineScope.Phase"/> 而非常量**：
    /// <list type="bullet">
    /// <item><c>canceled:&lt;相位&gt;</c> —— 外部取消（换帧/关窗/让位）。**不得计入降级分子**：
    /// 它不表示帧源缺失，混入会让「帧不可用」的统计分母与分子同时失真。</item>
    /// <item><c>deadline-exceeded:compose</c> —— 合成相位超预算（聚拢已过，是一帧画不出来）。</item>
    /// </list>
    /// <para><c>deadline-exceeded:gather</c> 自 2026-11-14 起不再产生：聚拢超界若已拿到结果，走「迟到聚拢」
    /// 通道继续（见 Render 内 <c>gatherLate</c>），越界证据由 <see cref="DeadlineScope.Dispose"/> 的
    /// <c>deadline.scope.exceeded</c> 记账；只有外部取消才在这里早退。</para>
    /// 相位必须在码里：只有一个 <c>:frame</c> 时无法判定该修聚拢还是修合成（两个数量级的差异）。
    /// </remarks>
    private RefreshArtifact DeadlineUnchanged(string reasonCode, string phase)
    {
        // 归因码由**调用点**给出（它已在本拍一次性取过 Canceled/Expired），本方法只做拼装+记账，
        // 不再回头读 deadline 的状态——那是同一事实在第二个瞬间的第二次判定。
        var reason = reasonCode + ":" + (string.IsNullOrEmpty(phase) ? UnknownTokens.Narrow : phase);
        WriteDeadlineReason(reasonCode, phase);
        return RefreshArtifact.Unchanged(_lastFingerprint ?? reason, "0");
    }

    /// <summary>
    /// 「本拍没有出帧」的降级行**唯一实现**（含提交闸等待超界等非车道出口）。
    /// <para>降级发射单源：与帧泵共用 5s 折叠 + <c>.repeat</c> 计次，禁止各处再写一份逐拍不折叠的同义行。</para>
    /// <para><c>resubmitInFlight</c>：同一在途闸的当前阻塞键数（0 ⇒ 闸已收敛，本次失败是新问题而非积压）。</para>
    /// </summary>
    private void WriteDeadlineReason(string reasonCode, string phase)
    {
        var reason = reasonCode + ":" + (string.IsNullOrEmpty(phase) ? UnknownTokens.Narrow : phase);
        Share.SurfacePaint.Compat.SurfaceDegradationLog.Write(
            reason, SlotKey, Share.SurfacePaint.Engine.SurfaceEngineFramePump.ResubmitInFlight);
    }

    /// <summary>
    /// 聚拢侧的采集入口（<c>surface-frame-input</c> 的唯一 producer 调用它）：把宿主的本拍尝试**唯一回写**进账本，
    /// 并把账本裁决后的可用输入交给聚拢管线。
    /// <para>为什么这里返回的是「裁决后」而不是「本拍产出」：装饰阶段按 <see cref="SurfaceFrameContext.Cards"/> 建角色，
    /// 沿用上一拍输入时必须把同一份卡片写进 context，否则合成输入与装饰产物来自两拍。</para>
    /// </summary>
    private SurfaceFrameInput? CaptureForGather()
    {
        _inputs.Offer(_capture());
        return _inputs.Resolve().Input;
    }

    /// <summary>
    /// 最近一次**产出**的帧输入（**只读投影**；唯一持有者是本渲染器的输入账本 SurfaceCaptureInputLedger）。
    /// <para>宿主用它判断「本拍能否零封送复用」：不得在宿主里另存一份「上一次采集结果」——
    /// 两份 last-usable 的失效互不可见（一处推进、另一处不知道），「上一次可用输入」就会有两个真相。</para>
    /// </summary>
    public SurfaceFrameInput? LastUsableInput => _inputs.LastUsable();

    /// <summary>
    /// 拍输入生命周期的**唯一所有者**：本拍尝试、最近一次可用输入，以及「本拍最终能不能给出输入」的裁决都在这里。
    /// <para>三个时机各一处，读这一个类即可：<see cref="BeginBeat"/>（清理）→ <see cref="Offer"/>（回写本拍尝试）
    /// → <see cref="Resolve"/>（读取本拍可用输入）。</para>
    /// <para>为什么必须把「本拍尝试」与「最近一次可用输入」分成两份状态：单拍采集缺席（布局中/封送超时/未尝试）
    /// 不构成「输入消失」的证据；把本拍失败结果写回去会让上一拍已成立的输入被空值覆盖，
    /// 于是任何一次单拍缺席都直接 Blocked。</para>
    /// </summary>
    private sealed class SurfaceCaptureInputLedger
    {
        private SurfaceFrameInput? _lastUsable;
        private SurfaceCaptureAttempt _attempt = SurfaceCaptureAttempt.None;

        /// <summary>拍边界清理：本拍尝试归零；**不动**上一拍可用输入。</summary>
        internal void BeginBeat() => _attempt = SurfaceCaptureAttempt.None;

        /// <summary>回写本拍尝试（唯一写入点）。只有**产出**才推进可用输入；缺席不覆盖已成立的输入。</summary>
        internal void Offer(SurfaceCaptureAttempt attempt)
        {
            _attempt = attempt;
            if (attempt.Produced) _lastUsable = attempt.Input;
        }

        /// <summary>
        /// 最近一次**产出**的输入（只读投影：聚拢侧读视口用；宿主的零封送复用读 <see cref="LastUsableInput"/>）。
        /// <para>这是「上一次可用输入」的**唯一持有者**——宿主不得另存一份（两份的推进/失效互不可见）。</para>
        /// </summary>
        internal SurfaceFrameInput? LastUsable() => _lastUsable;

        /// <summary>
        /// 读取本拍可用输入（唯一读取点）。产出 ⇒ 用它；缺席且该缺席允许沿用 ⇒ 沿用上一拍可用输入；
        /// 其余缺席 ⇒ 显式原因。每个缺席成员都必须逐条归类，不允许折叠成同一个答案。
        /// </summary>
        internal (SurfaceFrameInput? Input, SurfaceCaptureAbsence Absence) Resolve()
        {
            // 产出（新建采集与「沿用」同属产出：Reused 只改来源标记，不改 Produced）⇒ 直接给输入。
            // 「沿用」不是缺席，因此不进入下面的缺席分类——它没有、也不应该有缺席分支。
            if (_attempt.Produced) return (_attempt.Input, SurfaceCaptureAbsence.NotAttempted);

            var absence = _attempt.Absence;
            var reusable = CanReuse(absence);

            return reusable && _lastUsable is not null
                ? (_lastUsable, SurfaceCaptureAbsence.NotAttempted)
                : (null, absence);
        }

        /// <summary>
        /// 缺席 → 「能否沿用上一拍可用输入」的**唯一映射**（逐成员归类，不得折叠成同一个答案）。
        /// <para>用 switch <b>表达式</b>而不是 switch 语句：表达式按**具名成员全覆盖**判定——
        /// 新增具名缺席成员 ⇒ CS8509 在编译期响；未命名值（如 <c>(SurfaceCaptureAbsence)99</c>）
        /// 不在具名集合内，运行期由编译器生成的 SwitchExpressionException 抛出，不静默归进任何一类。
        /// 因此这里**不需要也没有** discard 臂（<c>_ =&gt;</c> 会把 CS8509 的编译期守卫一起关掉）。</para>
        /// </summary>
        private static bool CanReuse(SurfaceCaptureAbsence absence) => absence switch
        {
            // 「本拍还做不了」：上一拍内容仍然有效，沿用不会造出假像素（指纹未变即不交付）。
            SurfaceCaptureAbsence.NotAttempted => true,
            SurfaceCaptureAbsence.MarshalTimeout => true,
            SurfaceCaptureAbsence.ViewportInvalid => true,
            // 「做完了但没有卡」与「窗口没了」：沿用会把已消失的内容 / 死窗口的输入重新合成进来。
            SurfaceCaptureAbsence.CaptureEmpty => false,
            SurfaceCaptureAbsence.WindowDisposed => false,
        };
    }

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

    /// <summary>
    /// 失败链文本（外层 → 内层）。日志只记最外层消息会把可指认原因（如
    /// <c>surface-card-face-missing</c> 的 backend/reason）丢掉，排障只能停在「哪张卡」。
    /// </summary>
    private static string DescribeFailureChain(Exception ex)
    {
        var messages = new List<string>();
        for (var current = ex; current is not null; current = current.InnerException)
            messages.Add(current.Message);
        return string.Join(" <- ", messages);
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
