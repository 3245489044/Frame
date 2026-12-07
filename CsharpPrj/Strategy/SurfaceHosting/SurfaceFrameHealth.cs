#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using ContractFramework.Facts;
using ContractFramework.Observability;
using Modules.Threading.Orchestration;
using Share.SurfacePaint.Hosting;
using Strategy.Refresh.Model;
using Strategy.SurfaceHosting.Present;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 窗口帧健康读数（启动报告/诊断用，只写不参与渲染决策）：把「有没有合成帧」「会话是否打开」
/// 「最近一次不可用原因」收敛为一处可读事实，避免只能从日志里数 <c>surface-frame-module-unavailable</c>。
/// <para><b>健康事实的唯一读出面</b>：<see cref="Snapshot"/> 是本工程与载体共用的**唯一**快照入口；
/// 载体侧的明细计数（采集/交付/指针）经 <see cref="RegisterDetail"/> 注册一次后并入同一快照，
/// 不再各自另立 <c>Snapshot()</c>（<c>DimensionReductionGate</c> |L|=1）。</para>
/// <para><b>「合成发生过几次」只此一账</b>：本类不持有自己的合成计数，只投影
/// <see cref="SurfaceFrameComposer.ComposeCalls"/>（生产者侧写入，skip 拍不计）与
/// <see cref="SurfaceFrameComposer.ComposeSkips"/>；两数同源，不会再出现「健康面说合成了、合成器说没合成」。</para>
/// <para><b>口径</b>：进程总量 = <see cref="ComposedFrames"/>；窗口累计增量 = 快照键 <c>composeCallsWindow</c>
/// （跨窗口重入累加）。两者不同名不同义，禁止再把窗口增量写进 <c>composeCalls</c>（E1/E2）。</para>
/// <para>crit:micro —— 快照里的计数全是 micro 统计，不得充当「渲染正确/帧可用」的放行依据
/// （<c>AX.MacroMicroSeparation</c>）；像素正确性只能由探针/金样判定。</para>
/// </summary>
public static class SurfaceFrameHealth
{
    /// <summary>无窗口身份时的兜底账本键（单进程诊断 / 测试夹具）。</summary>
    private const string ProcessWindow = "process";

    private static readonly ConcurrentDictionary<string, WindowLedger> Windows =
        new(StringComparer.Ordinal);

    private static readonly WindowLedger ProcessLedger = new(ProcessWindow);

    private static WindowLedger? _activeLedger;
    private static string? _sessionView;

    /// <summary>物理窗口 ID → 会话视图 ID；推进账与拉取明细共用同一别名解析。</summary>
    private static readonly ConcurrentDictionary<string, string> WindowViews =
        new(StringComparer.Ordinal);
    private static string? _lastBlockedReason;
    // 按窗口注册的**拉取式**明细（主动采样）：键 = windowId，值 = 只读构建器。
    // 周期打印禁令后，明细只在 Snapshot/SnapshotFor 被调用时计算，不存在定时器驱动的发射。
    private static readonly ConcurrentDictionary<string, WindowDetailEntry> WindowDetails =
        new(StringComparer.Ordinal);
    private static long _windowDetailTokenSequence;
    private static readonly IReadOnlyDictionary<string, object?> EmptyDetail =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    private sealed record WindowDetailEntry(
        long Token,
        Func<IReadOnlyDictionary<string, object?>> Provider);

    /// <summary>窗口明细注册凭据；注销时校验身份，陈旧 owner 不能删除同窗口的新注册。</summary>
    public sealed class WindowDetailRegistration : IDisposable
    {
        internal WindowDetailRegistration(string window, long token)
        {
            Window = window;
            Token = token;
        }

        internal string Window { get; }

        internal long Token { get; }

        /// <summary>幂等注销；若同窗口已由新 owner 重新注册，本调用不产生任何影响。</summary>
        public void Unregister() => UnregisterWindowDetail(Window, Token);

        void IDisposable.Dispose() => Unregister();
    }

    // 合成未发生的分出口账（**唯一写入者** = SurfaceFrameRefreshRenderer 的 Compose 出口）。
    // 存在理由：车道把票判成 Superseded/Dropped/Rejected/... 时渲染器原本直接 Unchanged 返回，
    // 既不落日志也不计数 ⇒ 「一拍没合成」在健康面完全不可见（AX.NoSilentOutlet 的静默省略）。
    private static long _composeSuperseded;
    private static long _composeDropped;
    private static long _composeRejected;
    private static long _composeCanceled;
    private static long _composeTimedOut;
    private static long _composeFaulted;
    private static long _composeQueueMicros = -1; // 内部哨兵：最近一次未合成出口的排队等待（-1 = 尚未发生；**不对外发布**）
    private static long _cycles;
    private static CycleProjection? _lastCycle;

    /// <summary>旧参数的兼容投影；新代码使用 <see cref="RecordAdvance(string, SurfaceFrameAdvanceSnapshot)"/>。</summary>
    public static void RecordAdvance(
        SurfaceFrameAdvanceDecision decision,
        string reason,
        int intervalMs,
        int pendingRenderCount,
        bool backpressured)
    {
        var snapshot = new SurfaceFrameAdvanceSnapshot(
            0, 0, decision.ToString().ToLowerInvariant(), reason, intervalMs,
            pendingRenderCount, backpressured,
            new SurfaceFrameAdvanceCounters(0, 0, 0, 0, 0), null,
            SurfaceFrameVisibility.Allow);
        lock (ProcessLedger.AdvanceGate) ProcessLedger.Advance = snapshot;
    }

    /// <summary>把某物理窗口的协议快照写入其绑定视图账本；不同窗口不再互相覆盖。</summary>
    public static void RecordAdvance(string window, SurfaceFrameAdvanceSnapshot snapshot)
    {
        var ledger = LedgerForWrite(window);
        lock (ledger.AdvanceGate) ledger.Advance = snapshot;
    }

    /// <summary>绑定物理窗口与帧会话视图；视图未知时不创建猜测别名。</summary>
    public static void BindWindowView(string window, string? view)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(window);
        if (string.IsNullOrWhiteSpace(view)) return;
        if (WindowViews.TryGetValue(window, out var current)
            && string.Equals(current, view, StringComparison.Ordinal))
            return;
        WindowViews[window] = view;
        _ = LedgerForView(view);
    }

    /// <summary>解析物理窗口当前绑定的视图；未绑定返回 null。</summary>
    public static string? ViewOfWindow(string window)
        => WindowViews.TryGetValue(window, out var view) ? view : null;

    /// <summary>注销物理窗口的明细和别名；保留视图累计账本供本次运行诊断。</summary>
    public static void UnregisterWindow(string window)
    {
        WindowDetails.TryRemove(window, out _);
        WindowViews.TryRemove(window, out _);
    }

    private static WindowLedger LedgerForWrite(string window)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(window);
        return WindowViews.TryGetValue(window, out var view)
            ? LedgerForView(view)
            : LedgerForView(window);
    }

    private static WindowLedger LedgerForView(string view)
        => string.Equals(view, ProcessWindow, StringComparison.Ordinal)
            ? ProcessLedger
            : Windows.GetOrAdd(view, static key => new WindowLedger(key));

    private static string ResolveWindowKey(string window)
        => WindowViews.TryGetValue(window, out var view) ? view : window;

    // 上屏终态（**唯一写入者** = 载体上屏账的唯一写点 SurfacePresentHost.Hook.Record，逐终态归账）：
    // 与「合成了几帧」分开记账——合成成功不等于 present 段拿到了可上屏的图，健康面必须能分别读出这两件事。
    // 交付语义唯一裁决 = PresentOutcomeSemantics（Strategy.SurfaceHosting.Present），本类不自带解释：
    // deliveredFrames = PresentOutcomeSemantics.DeliveredDefinition（新合成 + 同代复用）；
    // freshDeliveredFrames = 其中的「本拍新合成」次数（复用不计数）。
    // 为什么不挂在窗体 Paint（PresentTo）：本窗体客户区被 Dock=Fill 根容器覆盖，WM_PAINT 可能永不发生。
    private static long _deliveredFrames;
    private static long _freshDeliveredFrames;
    private static long _lastDeliveredTickMs;

    // 真实落笔（blit 成功）次数：与「有可上屏合成图」分列，回答「是否真的画到了屏幕」。
    // deliveredFrames 只回答「present 段产出过可上屏的图」，不能冒充已贴屏（2026-11-30 健康面歧义）。
    private static long _paintedBlits;

    /// <summary>
    /// 合成车道不可用 ⇒ 就地合成（回退）次数（**唯一写者** = <c>SurfacePresentHost.StartCompose</c>）。
    /// <para>回退本身是「UI 线程同步整窗合成」，违反「单一落笔」；此前只在代码里能看出来，健康面没有出口。
    /// 策略档由 <c>WF_SURFACE_COMPOSE_LANE_POLICY</c> 声明（<c>inline</c> 默认 / <c>fail-fast</c>），
    /// 二者都记本账——否则「回退已消失」与「没接过车道」不可分辨。</para>
    /// </summary>
    private static long _composeLaneFallbacks;
    private static string _composeLanePolicy = "unknown";

    /// <summary>记一次合成车道回退（<paramref name="policy"/> = 当前策略档受控词）。</summary>
    public static void RecordComposeLaneFallback(string policy)
    {
        Interlocked.Increment(ref _composeLaneFallbacks);
        Volatile.Write(ref _composeLanePolicy, policy);
    }

    /// <summary>合成车道回退累计次数（crit:micro）。</summary>
    public static long ComposeLaneFallbacks => Interlocked.Read(ref _composeLaneFallbacks);

    // 阶段身份：三本账各有唯一生产者，不得跨阶段直接比较（StageChain 是唯一合法投影口）。
    private static readonly StageId CompositionStage =
        StageId.Of("composition", "SurfaceFrameComposer");
    private static readonly StageId PresentationEntryStage =
        StageId.Of("presentation-entry", "SurfacePresentHost.EnsureComposite");
    private static readonly StageId DeliveryStage =
        StageId.Of("delivery", "SurfacePresentHost.EnsureComposite");

    // 上屏段**入口**账：与上屏终态分列。入口计数为 0 表示下游从未被进入，
    // 而不是「下游执行失败」——这正是「合成 8 帧 / 交付 0 帧」长期被误读的原因。
    private static long _presentationEntries;

    /// <summary>
    /// 记一次「上屏段被进入」（含无宿主/无快照/无内容等早退）。**唯一写者** =
    /// <c>SurfacePresentHost.EnsureComposite</c> 入口，每进入一次记一次，与结果无关。
    /// </summary>
    public static void RecordPresentationEntry()
    {
        Interlocked.Increment(ref _presentationEntries);
        Interlocked.Increment(ref ActiveLedger.PresentationEntries);
    }

    /// <summary>上屏段入口累计进入次数（含早退）。crit:micro</summary>
    public static long PresentationEntries => Interlocked.Read(ref _presentationEntries);

    /// <summary>
    /// 呈现链路的**唯一**跨阶段结论：composition → presentation-entry → delivery。
    /// <para>取代旧的「合成过但从未上屏」表述——后者把两个不同生产者的计数放在一起比较，
    /// 无法区分「下游没入口」与「下游执行了但没贴上屏」。</para>
    /// </summary>
    public static StageChainState PresentationChain => StageChain.Evaluate(
        "presentation",
        CompositionStage, ComposedFrames,
        PresentationEntryStage, PresentationEntries,
        DeliveryStage, DeliveredFrames);

    /// <summary>
    /// 按上屏终态归一次账（**唯一调用链** = <c>SurfacePresentHost.Hook.Record</c> → 本方法）。
    /// <para>交付判定不在此处解释：统一走 <see cref="PresentOutcomeSemantics.IsDelivered"/> /
    /// <see cref="PresentOutcomeSemantics.IsFresh"/>，避免窗口账与进程账对同一枚举各自理解。</para>
    /// <para>非交付终态（五条空交付）不计数；因此「申请 &gt; 交付」的差额可从账本直接读出。</para>
    /// </summary>
    public static void RecordPresent(PresentOutcome outcome)
    {
        if (!PresentOutcomeSemantics.IsDelivered(outcome)) return;
        var ledger = ActiveLedger;
        Interlocked.Increment(ref _deliveredFrames);
        Interlocked.Increment(ref ledger.DeliveredFrames);
        if (PresentOutcomeSemantics.IsFresh(outcome))
        {
            Interlocked.Increment(ref _freshDeliveredFrames);
            Interlocked.Increment(ref ledger.FreshDeliveredFrames);
        }

        var tick = Environment.TickCount64;
        Volatile.Write(ref _lastDeliveredTickMs, tick);
        Volatile.Write(ref ledger.LastDeliveredTickMs, tick);
    }

    /// <summary>
    /// 累计「present 段产出可上屏合成图」的次数（新合成 + 同代复用）。crit:micro
    /// <para>语义唯一裁决 = <see cref="PresentOutcomeSemantics.DeliveredDefinition"/>；
    /// 与「刷新路径是否发起过 present 请求」不是同一事实，也**不是**「已贴屏」（后者读 <see cref="PaintedBlits"/>）。</para>
    /// </summary>
    public static long DeliveredFrames => Interlocked.Read(ref _deliveredFrames);

    /// <summary>累计「本拍新合成后上屏」帧数（同代复用不计数：那是同一帧的再次呈现）。crit:micro</summary>
    public static long FreshDeliveredFrames => Interlocked.Read(ref _freshDeliveredFrames);

    /// <summary>
    /// 记一次**真实落笔**（<see cref="ISurfacePresenter"/> blit 成功）。
    /// <para>写点 = 整窗贴图与控件块贴图的成功出口；与 <see cref="RecordPresent"/> 分列，
    /// 后者只表示「有可上屏合成图」（含复用），不能拿来判定「是否真的画到了屏幕」。</para>
    /// </summary>
    public static void RecordPaintedBlit()
    {
        Interlocked.Increment(ref _paintedBlits);
        Interlocked.Increment(ref ActiveLedger.PaintedBlits);
    }

    /// <summary>累计真实落笔次数（整窗 + 控件块；crit:micro）。</summary>
    public static long PaintedBlits => Interlocked.Read(ref _paintedBlits);

    /// <summary>距最近一次上屏（含复用）的毫秒数；null = 本进程从未上屏过。</summary>
    public static long? LastDeliveredAgeMs
    {
        get
        {
            var tick = Volatile.Read(ref _lastDeliveredTickMs);
            return tick == 0 ? null : Math.Max(0, Environment.TickCount64 - tick);
        }
    }

    /// <summary>
    /// 交付终态（**单一可判定事实**，由已有计数派生，不另立账本）：
    /// <c>delivered</c> = 至少上过屏；<c>composed-not-delivered</c> = 合成过但从未上屏；
    /// <c>not-composed</c> = 跑过拍但未合成；<c>not-requested</c> = 尚未请求过。
    /// <para>注意：<c>delivered</c> 只回答"曾经上过屏"，不回答"当前这一帧是否最新"——新鲜度读 <see cref="LastDeliveredAgeMs"/>。</para>
    /// </summary>
    public static string DeliveryState
    {
        get
        {
            if (Volatile.Read(ref _lastDeliveredTickMs) != 0) return "delivered";
            var chain = PresentationChain;
            // 断在下游**入口**与断在下游**出口**是两种不同缺陷，不得共用 composed-not-delivered。
            if (chain.State == StageChainStates.DownstreamNotEntered)
                return StageChainStates.DownstreamNotEntered;
            if (chain.State == StageChainStates.DownstreamEnteredNotTerminal)
                return "composed-not-delivered";
            return Interlocked.Read(ref _cycles) > 0 ? "not-composed" : "not-requested";
        }
    }

    /// <summary>累计合成帧数（**投影**：<see cref="SurfaceFrameComposer.ComposeCalls"/>；内容等价被跳过的拍不计）。crit:micro</summary>
    public static long ComposedFrames => SurfaceFrameComposer.ComposeCalls;

    /// <summary>累计「输入等价、未产像素」的跳过拍数（**投影**：<see cref="SurfaceFrameComposer.ComposeSkips"/>）。crit:micro</summary>
    public static long ComposeSkips => SurfaceFrameComposer.ComposeSkips;

    /// <summary>
    /// 最近一次未合成出口的排队耗时（毫秒）。**null = 尚无未合成出口**（不是 0 ms）。
    /// 对外只经快照发布，未发生一律渲染为 <see cref="UnknownTokens.Dash"/>（单一占位词），
    /// 不再用 <c>-1</c> 这种值域值冒充「无值」。
    /// </summary>
    private static double? LastComposeQueueMs
        => Interlocked.Read(ref _composeQueueMicros) < 0
            ? null
            : Interlocked.Read(ref _composeQueueMicros) / 1000.0;

    /// <summary>
    /// 记录一次刷新周期的**契约结论**（<see cref="RefreshCycleResult"/> 投影，**唯一写者** = 帧宿主每拍调用一次）。
    /// <para>健康快照因此可直接读出「本帧是否有效 + 为什么」，不再由 <c>LastGeneration&gt;0</c>、<c>composeMs==0</c>
    /// 之类的渲染器内部计数二次推导（<c>logic.md:P7</c> macro/micro 分离）。</para>
    /// <para>整体以不可变记录原子换入：读侧不会读到「结论取自 A 拍、耗时取自 B 拍」的拼接。</para>
    /// </summary>
    /// <remarks>public 而非 internal：调用方帧宿主在 FrontEndDriven 程序集，internal 成员不会出现在引用程序集的成员表里。</remarks>
    public static void RecordCycle(RefreshCycleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var ledger = ActiveLedger;
        Interlocked.Increment(ref _cycles);
        Interlocked.Increment(ref ledger.Cycles);
        var failure = result.Failure;
        // 失败拍没有玻璃像素证据：落定 none（而非保留上次值/默认 unknown），
        // 否则「合成过但失败」与「从未合成」不可区分，断言只能读到默认值。
        if (failure is not null) SurfaceFrameComposer.RecordGlassFidelityNone();
        Volatile.Write(ref ledger.GlassFidelity, SurfaceFrameComposer.LastGlassFidelity);
        var projection = new CycleProjection(
            result.Outcome.ToString(),
            result.Delivered,
            Math.Round(result.Duration.TotalMilliseconds, 2),
            failure?.Kind ?? UnknownTokens.Dash,
            failure?.Stage ?? UnknownTokens.Dash,
            failure?.Scope ?? UnknownTokens.Dash,
            failure?.Subject is { Length: > 0 } subject ? subject : UnknownTokens.Dash,
            failure?.Detail is { Length: > 0 } detail ? detail : UnknownTokens.Dash,
            failure?.RetryClass.ToString() ?? UnknownTokens.Dash,
            result.Trigger.ToString());
        Volatile.Write(ref _lastCycle, projection);
        Volatile.Write(ref ledger.LastCycle, projection);
    }

    /// <summary>
    /// 最近一次刷新周期的契约结论（null ⇒ 尚未跑过一拍）。
    /// <para>失败不只留原因码：阶段/范围/主体/细节/重试分类同拍投影。否则健康面只能报
    /// <c>render-threw</c> 这类无归因事实（异常类型与卡键都在 <see cref="RefreshFailure"/> 里，
    /// 只投影 <c>Kind</c> 等于把它们丢掉，判据因此不可判）。</para>
    /// </summary>
    private sealed record CycleProjection(
        string Outcome,
        bool Delivered,
        double DurationMs,
        string Failure,
        string FailureStage,
        string FailureScope,
        string FailureSubject,
        string FailureDetail,
        string FailureRetryClass,
        string Trigger);

    /// <summary>
    /// 单窗口账本：所有经本类记账的计数/最近原因按窗口分账。
    /// <para>合成次数仍由 <see cref="SurfaceFrameComposer"/> 提供进程总量；窗口账本记录「激活时的基线」，
    /// 切走时冻结增量。这样顺序打开多个窗口时，各窗口的合成增量可归因；并发窗口的精确归因需合成器侧
    /// 暴露窗口身份（待协调项）。</para>
    /// </summary>
    private sealed class WindowLedger
    {
        public WindowLedger(string window)
        {
            Window = window;
            GlassFidelity = SurfaceFrameComposer.GlassFidelityUnknown;
        }

        public string Window { get; }
        public bool IsActive { get; private set; }
        public long ComposeCallsBase { get; private set; }
        public long ComposeSkipsBase { get; private set; }
        public long ComposeCallsCarry { get; private set; }
        public long ComposeSkipsCarry { get; private set; }
        public long FrozenComposeCalls { get; private set; } = -1;
        public long FrozenComposeSkips { get; private set; } = -1;
        public long ComposeSuperseded;
        public long ComposeDropped;
        public long ComposeRejected;
        public long ComposeCanceled;
        public long ComposeTimedOut;
        public long ComposeFaulted;
        public long ComposeQueueMicros = -1;
        public long Cycles;
        public CycleProjection? LastCycle;
        public long DeliveredFrames;
        public long FreshDeliveredFrames;
        public long LastDeliveredTickMs;
        public long PaintedBlits;
        public long PresentationEntries;
        public string? LastBlockedReason;
        public string GlassFidelity;
        public readonly object AdvanceGate = new();
        public SurfaceFrameAdvanceSnapshot? Advance;

        /// <summary>激活窗口：只换合成总量基线；已累计的增量留在 <see cref="ComposeCallsCarry"/>（窗口重入不丢历史）。</summary>
        public void Activate(long composeCalls, long composeSkips)
        {
            IsActive = true;
            ComposeCallsBase = composeCalls;
            ComposeSkipsBase = composeSkips;
            FrozenComposeCalls = -1;
            FrozenComposeSkips = -1;
        }

        /// <summary>切走窗口：把本次激活期增量累加进 carry 并冻结，避免后续别的窗口合成被算到本窗口（E2）。</summary>
        public void Freeze()
        {
            if (!IsActive) return;
            // 先按「仍激活」取本窗口累计（carry + 本次激活增量），再落冻结值。
            ComposeCallsCarry = ComposeCallsOf(this);
            ComposeSkipsCarry = ComposeSkipsOf(this);
            FrozenComposeCalls = ComposeCallsCarry;
            FrozenComposeSkips = ComposeSkipsCarry;
            IsActive = false;
        }
    }

    private static WindowLedger ActiveLedger => Volatile.Read(ref _activeLedger) ?? ProcessLedger;

    private static long ComposeCallsOf(WindowLedger ledger)
        => string.Equals(ledger.Window, ProcessWindow, StringComparison.Ordinal) || ledger.IsActive
            ? ledger.ComposeCallsCarry + Math.Max(0, SurfaceFrameComposer.ComposeCalls - ledger.ComposeCallsBase)
            : ledger.FrozenComposeCalls;

    private static long ComposeSkipsOf(WindowLedger ledger)
        => string.Equals(ledger.Window, ProcessWindow, StringComparison.Ordinal) || ledger.IsActive
            ? ledger.ComposeSkipsCarry + Math.Max(0, SurfaceFrameComposer.ComposeSkips - ledger.ComposeSkipsBase)
            : ledger.FrozenComposeSkips;

    private static StageChainState ChainOf(WindowLedger ledger) => StageChain.Evaluate(
        "presentation",
        CompositionStage, ComposeCallsOf(ledger),
        PresentationEntryStage, Interlocked.Read(ref ledger.PresentationEntries),
        DeliveryStage, Interlocked.Read(ref ledger.DeliveredFrames));

    private static string DeliveryStateOf(WindowLedger ledger)
    {
        if (Volatile.Read(ref ledger.LastDeliveredTickMs) != 0) return "delivered";
        var chain = ChainOf(ledger);
        if (chain.State == StageChainStates.DownstreamNotEntered) return StageChainStates.DownstreamNotEntered;
        if (chain.State == StageChainStates.DownstreamEnteredNotTerminal) return "composed-not-delivered";
        return Interlocked.Read(ref ledger.Cycles) > 0 ? "not-composed" : "not-requested";
    }

    private static long? LastDeliveredAgeOf(WindowLedger ledger)
    {
        var tick = Volatile.Read(ref ledger.LastDeliveredTickMs);
        return tick == 0 ? null : Math.Max(0, Environment.TickCount64 - tick);
    }

    private static double? ComposeQueueMsOf(WindowLedger ledger)
    {
        var micros = Interlocked.Read(ref ledger.ComposeQueueMicros);
        return micros < 0 ? null : micros / 1000.0;
    }

    /// <summary>
    /// 记一次「本拍未合成」的车道出口（**唯一写者**）。
    /// <para>按 <see cref="WorkOutcome"/> 分账而不是只记一个总数：取代/丢弃/拒绝/取消/超时/故障的处置方向完全不同
    /// （取代=有更新的票会跑；丢弃=队列策略；拒绝=准入/容量；取消=外部让位；超时=单个执行体太慢；故障=代码缺陷）。</para>
    /// </summary>
    /// <param name="outcome">车道结果分类。</param>
    /// <param name="queueMs">该票在车道里的排队耗时（毫秒；未知传 0）。</param>
    internal static void RecordComposeExit(WorkOutcome outcome, double queueMs)
    {
        var ledger = ActiveLedger;
        switch (outcome)
        {
            case WorkOutcome.Superseded:
                Interlocked.Increment(ref _composeSuperseded);
                Interlocked.Increment(ref ledger.ComposeSuperseded);
                break;
            case WorkOutcome.Dropped:
                Interlocked.Increment(ref _composeDropped);
                Interlocked.Increment(ref ledger.ComposeDropped);
                break;
            case WorkOutcome.Rejected:
                Interlocked.Increment(ref _composeRejected);
                Interlocked.Increment(ref ledger.ComposeRejected);
                break;
            case WorkOutcome.Cancelled:
                Interlocked.Increment(ref _composeCanceled);
                Interlocked.Increment(ref ledger.ComposeCanceled);
                break;
            case WorkOutcome.TimedOut:
                Interlocked.Increment(ref _composeTimedOut);
                Interlocked.Increment(ref ledger.ComposeTimedOut);
                break;
            case WorkOutcome.Faulted:
                Interlocked.Increment(ref _composeFaulted);
                Interlocked.Increment(ref ledger.ComposeFaulted);
                break;
            default:
                return; // Completed 归 SurfaceFrameComposer.ComposeCalls，不在此账
        }

        var micros = (long)Math.Round(Math.Max(0d, queueMs) * 1000.0);
        Interlocked.Exchange(ref _composeQueueMicros, micros);
        Interlocked.Exchange(ref ledger.ComposeQueueMicros, micros);
    }

    /// <summary>当前已打开的帧会话视图键（null ⇒ 尚未打开）。</summary>
    public static string? SessionView => Volatile.Read(ref _sessionView);

    /// <summary>最近一次不可用原因（会话打开后清空）。</summary>
    public static string? LastBlockedReason => Volatile.Read(ref _lastBlockedReason);

    internal static void RecordSessionOpen(string view)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(view);
        var previousView = Volatile.Read(ref _sessionView);
        var changed = !string.Equals(previousView, view, StringComparison.Ordinal);
        Volatile.Write(ref _sessionView, view);
        Volatile.Write(ref _lastBlockedReason, null);

        var ledger = Windows.GetOrAdd(view, static key => new WindowLedger(key));
        if (changed)
        {
            if (previousView is not null && Windows.TryGetValue(previousView, out var previous))
            {
                previous.Freeze();
            }

            ledger.Activate(SurfaceFrameComposer.ComposeCalls, SurfaceFrameComposer.ComposeSkips);
        }

        Volatile.Write(ref ledger.LastBlockedReason, null);
        Volatile.Write(ref _activeLedger, ledger);
    }

    /// <summary>
    /// 记录「最近一次失败原因」（覆盖写，不累计）。
    /// <para>public 而非 internal：调用方 <c>FrontEndDriven/Hosting/WinForms/Paint/SurfaceRefreshHost.cs</c>
    /// 与本程序集不同，internal 成员不会出现在引用程序集的成员表里（表现为 CS0117「未包含定义」）。</para>
    /// </summary>
    public static void RecordBlocked(string reason)
    {
        Volatile.Write(ref _lastBlockedReason, reason);
        Volatile.Write(ref ActiveLedger.LastBlockedReason, reason);
    }

    /// <summary>本拍成功拿到输入/合成 ⇒ 清空阻塞原因（阻塞原因只描述「最近一次」，不是累计）。</summary>
    public static void ClearBlocked()
    {
        Volatile.Write(ref _lastBlockedReason, null);
        Volatile.Write(ref ActiveLedger.LastBlockedReason, null);
    }

    /// <summary>
    /// 注册载体侧明细贡献者（**按窗口**；装配期一次，同窗口重复注册只保留第一份）。
    /// <para>提供者是拉取式：仅在健康快照被读取时执行，不得自持定时器、不得重置账本。</para>
    /// <para>返回凭据供 Detach 对称注销；旧调用方可忽略返回值，行为保持兼容。</para>
    /// </summary>
    /// <param name="window">窗口 / 会话视图键（与快照身份同源）。</param>
    /// <param name="detail">返回「字段名 → 值」的明细（键不得与健康三事实重名；返回 null 值照原样并入）。</param>
    public static WindowDetailRegistration RegisterWindowDetail(
        string window, Func<IReadOnlyDictionary<string, object?>> detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(window);
        ArgumentNullException.ThrowIfNull(detail);
        var token = Interlocked.Increment(ref _windowDetailTokenSequence);
        var registration = new WindowDetailRegistration(window, token);
        WindowDetails.TryAdd(window, new WindowDetailEntry(token, detail));
        return registration;
    }

    /// <summary>带身份校验的注销：只有当前条目持有同一 token 时才删除。</summary>
    public static bool UnregisterWindowDetail(string window, long token)
    {
        if (string.IsNullOrWhiteSpace(window) || token <= 0) return false;
        if (!WindowDetails.TryGetValue(window, out var current) || current.Token != token) return false;
        // ICollection.Remove(KeyValuePair) 在并发字典中同时校验键与值；current 是刚才读到的条目，
        // 若期间已被新 owner 替换，删除会失败，不能用无条件 TryRemove 误删新注册。
        return ((ICollection<KeyValuePair<string, WindowDetailEntry>>)WindowDetails)
            .Remove(new KeyValuePair<string, WindowDetailEntry>(window, current));
    }

    /// <summary>进程级明细注册（兼容入口；等价于 <see cref="RegisterWindowDetail"/> 的 process 槽）。</summary>
    public static WindowDetailRegistration RegisterDetail(Func<IReadOnlyDictionary<string, object?>> detail)
        => RegisterWindowDetail(ProcessWindow, detail);

    /// <summary>当前窗口的类型化快照（schema + window 身份）。</summary>
    public static SurfaceFrameHealthSnapshot SnapshotTyped() => Build(ActiveLedger);

    /// <summary>
    /// 指定窗口的类型化快照；该窗口从未打开 ⇒ <c>null</c>（不得把别的窗口/进程总量当成本窗口）。
    /// </summary>
    /// <param name="window">窗口 / 会话视图键。</param>
    public static SurfaceFrameHealthSnapshot? SnapshotFor(string window)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(window);
        var key = ResolveWindowKey(window);
        if (string.Equals(key, ProcessWindow, StringComparison.Ordinal)) return Build(ProcessLedger);
        return Windows.TryGetValue(key, out var ledger) ? Build(ledger) : null;
    }

    /// <summary>
    /// 单一健康快照（启动报告/诊断落一条可检索事实）。
    /// <para>字段 = 健康三事实 + 已注册的载体明细。返回字典是为了跨程序集按名取值；
    /// 类型化版本见 <see cref="SnapshotTyped"/> / <see cref="SnapshotFor"/>。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Snapshot()
    {
        var snapshot = new Dictionary<string, object?>(SnapshotTyped().ToDictionary(), StringComparer.Ordinal);
        // 进程总量只在 Snapshot() 提供（与声明同义）；窗口增量键是 composeCallsWindow。
        // SnapshotFor(window) 不掺进程总量，保持「只看本窗口」的承诺（E1）。
        snapshot["composeCalls"] = ComposedFrames;

        MergeDetail(ActiveLedger.Window, snapshot);
        foreach (var pair in WindowViews)
        {
            if (string.Equals(pair.Value, ActiveLedger.Window, StringComparison.Ordinal))
                MergeDetail(pair.Key, snapshot);
        }
        return snapshot;
    }

    /// <summary>
    /// 指定窗口的**主动采样**结果（类型化快照 + 该窗口的拉取式明细）。
    /// <para>窗口从未打开 ⇒ 空字典（不得把别的窗口/进程总量当成本窗口）。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, object?> SnapshotDetailFor(string window)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(window);
        var typed = SnapshotFor(window);
        if (typed is null) return EmptyDetail;
        var snapshot = new Dictionary<string, object?>(typed.ToDictionary(), StringComparer.Ordinal);
        MergeDetail(ResolveWindowKey(window), snapshot);
        if (!string.Equals(ResolveWindowKey(window), window, StringComparison.Ordinal))
            MergeDetail(window, snapshot);
        return snapshot;
    }

    private static void MergeDetail(string window, IDictionary<string, object?> snapshot)
    {
        var detail = DetailOf(window);
        if (detail.Count == 0 && !string.Equals(window, ProcessWindow, StringComparison.Ordinal))
            detail = DetailOf(ProcessWindow);
        if (detail.Count == 0) return;

        foreach (var pair in detail)
        {
            // 健康三事实是唯一真源：明细不得覆盖同名键（覆盖 = 第二账本）。
            if (!snapshot.ContainsKey(pair.Key)) snapshot[pair.Key] = pair.Value;
        }
    }

    private static IReadOnlyDictionary<string, object?> DetailOf(string window)
    {
        if (!WindowDetails.TryGetValue(window, out var entry)) return EmptyDetail;
        try
        {
            return entry.Provider();
        }
        catch
        {
            // 采样失败不得把健康面整体拖垮；缺失由快照消费方按 absent 处理。
            return EmptyDetail;
        }
    }

    private static SurfaceFrameHealthSnapshot Build(WindowLedger ledger)
    {
        var cycle = Volatile.Read(ref ledger.LastCycle);
        SurfaceFrameAdvanceSnapshot? advance;
        lock (ledger.AdvanceGate) advance = ledger.Advance;
        var chain = ChainOf(ledger);
        var process = string.Equals(ledger.Window, ProcessWindow, StringComparison.Ordinal);
        return new SurfaceFrameHealthSnapshot
        {
            Schema = SurfaceFrameHealthSnapshot.CurrentSchema,
            Window = ledger.Window,
            ComposeCallsWindow = ComposeCallsOf(ledger),
            ComposeSkips = ComposeSkipsOf(ledger),
            SessionView = process ? SessionView : ledger.Window,
            LastBlockedReason = Volatile.Read(ref ledger.LastBlockedReason),
            ComposeSuperseded = Interlocked.Read(ref ledger.ComposeSuperseded),
            ComposeDropped = Interlocked.Read(ref ledger.ComposeDropped),
            ComposeRejected = Interlocked.Read(ref ledger.ComposeRejected),
            ComposeCanceled = Interlocked.Read(ref ledger.ComposeCanceled),
            ComposeTimedOut = Interlocked.Read(ref ledger.ComposeTimedOut),
            ComposeFaulted = Interlocked.Read(ref ledger.ComposeFaulted),
            ComposeQueueMs = ComposeQueueMsOf(ledger),
            Cycles = Interlocked.Read(ref ledger.Cycles),
            LastCycleOutcome = cycle?.Outcome,
            LastCycleTrigger = cycle?.Trigger,
            LastCycleDelivered = cycle?.Delivered,
            LastCycleDurationMs = cycle?.DurationMs,
            LastCycleFailure = cycle?.Failure,
            LastCycleFailureStage = cycle?.FailureStage,
            LastCycleFailureScope = cycle?.FailureScope,
            LastCycleFailureSubject = cycle?.FailureSubject,
            LastCycleFailureDetail = cycle?.FailureDetail,
            LastCycleFailureRetryClass = cycle?.FailureRetryClass,
            LastAdvanceDecision = advance?.LastDecision,
            LastAdvanceReason = advance?.LastReason,
            AdvanceIntervalMs = advance?.IntervalMs,
            PendingRenderCount = advance?.PendingRenders,
            ReadbackBackpressured = advance?.Backpressured,
            Advance = advance,
            DeliveredFrames = Interlocked.Read(ref ledger.DeliveredFrames),
            FreshDeliveredFrames = Interlocked.Read(ref ledger.FreshDeliveredFrames),
            PaintedBlits = Interlocked.Read(ref ledger.PaintedBlits),
            ComposeLaneFallbacks = ComposeLaneFallbacks,
            ComposeLanePolicy = Volatile.Read(ref _composeLanePolicy),
            PresentationEntries = Interlocked.Read(ref ledger.PresentationEntries),
            PresentationChain = chain,
            LastDeliveredAgeMs = LastDeliveredAgeOf(ledger),
            DeliveryState = DeliveryStateOf(ledger),
            GlassFidelity = process
                ? SurfaceFrameComposer.LastGlassFidelity
                : Volatile.Read(ref ledger.GlassFidelity) ?? SurfaceFrameComposer.GlassFidelityUnknown,
        };
    }
}

/// <summary>
/// 窗口帧健康的**类型化快照**（schema 版本 + window 身份 + 全字段类型）。
/// <para>字典投影 <see cref="ToDictionary"/> 仅用于既有按名取值点；新代码应直接读本记录。</para>
/// </summary>
public sealed record SurfaceFrameHealthSnapshot
{
    /// <summary>当前 schema 版本；字段增删必须递增。</summary>
    public const string CurrentSchema = "surface-frame-health-v5";

    /// <summary>schema 版本。</summary>
    public string Schema { get; init; } = CurrentSchema;

    /// <summary>窗口 / 会话视图键（无会话 ⇒ <c>process</c>）。</summary>
    public string Window { get; init; } = "process";

    /// <summary>
    /// 本窗口合成调用次数的**累计增量**（跨重入累加；进程总量见 <see cref="SurfaceFrameHealth.ComposedFrames"/>）。
    /// <para>键名带 <c>Window</c> 后缀：同一句「合成次数」在两个 API 里不再同名不同义（E1）。</para>
    /// </summary>
    public long ComposeCallsWindow { get; init; }

    /// <summary>本窗口内容等价跳过的拍数。</summary>
    public long ComposeSkips { get; init; }

    /// <summary>会话视图键（无会话 ⇒ null）。</summary>
    public string? SessionView { get; init; }

    /// <summary>最近一次不可用原因。</summary>
    public string? LastBlockedReason { get; init; }

    /// <summary>被取代的合成出口次数。</summary>
    public long ComposeSuperseded { get; init; }

    /// <summary>被丢弃的合成出口次数。</summary>
    public long ComposeDropped { get; init; }

    /// <summary>被拒绝的合成出口次数。</summary>
    public long ComposeRejected { get; init; }

    /// <summary>被取消的合成出口次数。</summary>
    public long ComposeCanceled { get; init; }

    /// <summary>超时的合成出口次数。</summary>
    public long ComposeTimedOut { get; init; }

    /// <summary>故障的合成出口次数。</summary>
    public long ComposeFaulted { get; init; }

    /// <summary>最近一次未合成出口的排队毫秒（null = 尚未发生）。</summary>
    public double? ComposeQueueMs { get; init; }

    /// <summary>刷新周期数。</summary>
    public long Cycles { get; init; }

    /// <summary>最近一拍结论。</summary>
    public string? LastCycleOutcome { get; init; }

    /// <summary>最近一拍触发。</summary>
    public string? LastCycleTrigger { get; init; }

    /// <summary>最近一拍是否交付。</summary>
    public bool? LastCycleDelivered { get; init; }

    /// <summary>最近一拍耗时毫秒。</summary>
    public double? LastCycleDurationMs { get; init; }

    /// <summary>最近一拍失败码。</summary>
    public string? LastCycleFailure { get; init; }

    /// <summary>最近一拍失败阶段。</summary>
    public string? LastCycleFailureStage { get; init; }

    /// <summary>最近一拍失败范围。</summary>
    public string? LastCycleFailureScope { get; init; }

    /// <summary>最近一拍失败主体。</summary>
    public string? LastCycleFailureSubject { get; init; }

    /// <summary>最近一拍失败细节。</summary>
    public string? LastCycleFailureDetail { get; init; }

    /// <summary>最近一拍失败重试分类。</summary>
    public string? LastCycleFailureRetryClass { get; init; }

    /// <summary>最近一次帧推进判定（advance / hold / halt；null = 尚未判定）。</summary>
    public string? LastAdvanceDecision { get; init; }

    /// <summary>最近一次推进判定的原因码（受控词表）。</summary>
    public string? LastAdvanceReason { get; init; }

    /// <summary>最近一次推进判为 advance 时采用的间隔（毫秒）。</summary>
    public int? AdvanceIntervalMs { get; init; }

    /// <summary>判定时帧泵在途键数（与判定同源，不从别处再读一次）。</summary>
    public int? PendingRenderCount { get; init; }

    /// <summary>判定时的回读背压读数（观测用；不再决定整页节拍）。</summary>
    public bool? ReadbackBackpressured { get; init; }

    /// <summary>窗口协议完整快照；null = 尚未通过新入口记录。旧字段继续保留兼容。</summary>
    public SurfaceFrameAdvanceSnapshot? Advance { get; init; }

    /// <summary>上屏终态计数（含同代复用）。</summary>
    public long DeliveredFrames { get; init; }

    /// <summary>本拍新合成后上屏计数。</summary>
    public long FreshDeliveredFrames { get; init; }

    /// <summary>真实落笔次数。</summary>
    public long PaintedBlits { get; init; }

    /// <summary>合成车道不可用 ⇒ 就地合成（回退）累计次数。</summary>
    public long ComposeLaneFallbacks { get; init; }

    /// <summary>最近一次回退时的策略档（inline / fail-fast；unknown = 尚未回退）。</summary>
    public string ComposeLanePolicy { get; init; } = "unknown";

    /// <summary>上屏段入口次数。</summary>
    public long PresentationEntries { get; init; }

    /// <summary>合成 → 上屏入口 → 上屏终态的唯一跨阶段结论。</summary>
    public StageChainState PresentationChain { get; init; }

    /// <summary>距最近一次上屏的毫秒数（null = 从未上屏）。</summary>
    public long? LastDeliveredAgeMs { get; init; }

    /// <summary>交付终态（delivered / composed-not-delivered / ...）。</summary>
    public string DeliveryState { get; init; } = UnknownTokens.Dash;

    /// <summary>最近一帧玻璃兑现等级（exact / emulated / opaque / none / unknown）。</summary>
    public string GlassFidelity { get; init; } = SurfaceFrameComposer.GlassFidelityUnknown;

    /// <summary>字典投影（键名与历史 <see cref="SurfaceFrameHealth.Snapshot"/> 完全一致，另加 schema/window）。</summary>
    public IReadOnlyDictionary<string, object?> ToDictionary() => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["schema"] = Schema,
        ["window"] = Window,
        ["composeCallsWindow"] = ComposeCallsWindow,
        ["composeSkips"] = ComposeSkips,
        ["sessionView"] = SessionView ?? UnknownTokens.Dash,
        ["lastBlockedReason"] = LastBlockedReason ?? UnknownTokens.Dash,
        ["composeSuperseded"] = ComposeSuperseded,
        ["composeDropped"] = ComposeDropped,
        ["composeRejected"] = ComposeRejected,
        ["composeCanceled"] = ComposeCanceled,
        ["composeTimedOut"] = ComposeTimedOut,
        ["composeFaulted"] = ComposeFaulted,
        ["composeQueueMs"] = ComposeQueueMs is { } queueMs ? (object)queueMs : UnknownTokens.Dash,
        ["cycles"] = Cycles,
        ["lastCycleOutcome"] = LastCycleOutcome ?? UnknownTokens.Dash,
        ["lastCycleTrigger"] = LastCycleTrigger ?? UnknownTokens.Dash,
        ["lastCycleDelivered"] = LastCycleDelivered is { } delivered ? (object)delivered : UnknownTokens.Dash,
        ["lastCycleDurationMs"] = LastCycleDurationMs is { } duration ? (object)duration : UnknownTokens.Dash,
        ["lastCycleFailure"] = LastCycleFailure ?? UnknownTokens.Dash,
        ["lastCycleFailureStage"] = LastCycleFailureStage ?? UnknownTokens.Dash,
        ["lastCycleFailureScope"] = LastCycleFailureScope ?? UnknownTokens.Dash,
        ["lastCycleFailureSubject"] = LastCycleFailureSubject ?? UnknownTokens.Dash,
        ["lastCycleFailureDetail"] = LastCycleFailureDetail ?? UnknownTokens.Dash,
        ["lastCycleFailureRetryClass"] = LastCycleFailureRetryClass ?? UnknownTokens.Dash,
        ["lastAdvanceDecision"] = LastAdvanceDecision ?? UnknownTokens.Dash,
        ["lastAdvanceReason"] = LastAdvanceReason ?? UnknownTokens.Dash,
        ["advanceIntervalMs"] = AdvanceIntervalMs is { } interval ? (object)interval : UnknownTokens.Dash,
        ["pendingRenderCount"] = PendingRenderCount is { } pending ? (object)pending : UnknownTokens.Dash,
        ["readbackBackpressured"] = ReadbackBackpressured is { } backpressured ? (object)backpressured : UnknownTokens.Dash,
        ["advanceState"] = Advance is { } advance ? new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["episode"] = advance.EpisodeId,
            ["tick"] = advance.Tick,
            ["decision"] = advance.LastDecision ?? UnknownTokens.Dash,
            ["reason"] = advance.LastReason ?? UnknownTokens.Dash,
            ["intervalMs"] = advance.IntervalMs,
            ["advance"] = advance.Counters.Advance,
            ["hold"] = advance.Counters.Hold,
            ["halt"] = advance.Counters.Halt,
            ["haltTransitions"] = advance.Counters.HaltTransitions,
            ["repeatedHaltDecisions"] = advance.Counters.RepeatedHalt,
            ["visibility"] = advance.Visibility.ToString().ToLowerInvariant(),
            ["haltAgeMs"] = advance.Halt?.AgeMs ?? 0,
        } : UnknownTokens.Dash,
        ["deliveredFrames"] = DeliveredFrames,
        ["freshDeliveredFrames"] = FreshDeliveredFrames,
        ["paintedBlits"] = PaintedBlits,
        ["composeLaneFallbacks"] = ComposeLaneFallbacks,
        ["composeLanePolicy"] = ComposeLanePolicy,
        ["presentationEntries"] = PresentationEntries,
        ["presentationChain"] = PresentationChain.State,
        ["presentationBreakStage"] = PresentationChain.BreakStage ?? UnknownTokens.Dash,
        ["presentationBreakReason"] = PresentationChain.BreakReason ?? UnknownTokens.Dash,
        ["lastDeliveredAgeMs"] = LastDeliveredAgeMs is { } age ? (object)age : UnknownTokens.Dash,
        ["deliveryState"] = DeliveryState,
        ["glassFidelity"] = GlassFidelity,
    };
}
