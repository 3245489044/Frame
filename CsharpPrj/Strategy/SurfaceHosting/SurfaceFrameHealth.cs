#nullable enable

using System;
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
/// <para>crit:micro —— 快照里的计数全是 micro 统计，不得充当「渲染正确/帧可用」的放行依据
/// （<c>AX.MacroMicroSeparation</c>）；像素正确性只能由探针/金样判定。</para>
/// </summary>
public static class SurfaceFrameHealth
{
    private static string? _sessionView;
    private static string? _lastBlockedReason;
    private static Func<IReadOnlyDictionary<string, object?>>? _detail;
    private static int _detailRegistered;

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

    // 瞬态缺面观察（**唯一写入者** = 帧渲染器的 SurfaceTransientFaceMissingException 出口）：
    // Unchanged 本身不携带原因，持久缺面会因此伪装成「空闲」；这两个字段把「缺面在发生」变成可读事实。
    private static long _transientFaceBeats;
    private static string? _lastTransientFaceReason;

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
    public static void RecordPresentationEntry() => Interlocked.Increment(ref _presentationEntries);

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
        Interlocked.Increment(ref _deliveredFrames);
        if (PresentOutcomeSemantics.IsFresh(outcome)) Interlocked.Increment(ref _freshDeliveredFrames);
        Volatile.Write(ref _lastDeliveredTickMs, Environment.TickCount64);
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
    public static void RecordPaintedBlit() => Interlocked.Increment(ref _paintedBlits);

    /// <summary>累计真实落笔次数（整窗 + 控件块；crit:micro）。</summary>
    public static long PaintedBlits => Interlocked.Read(ref _paintedBlits);

    /// <summary>累计「瞬态缺面被推迟」的拍数（每次 SurfaceTransientFaceMissingException 记一次）。crit:micro</summary>
    public static long TransientFaceBeats => Interlocked.Read(ref _transientFaceBeats);

    /// <summary>
    /// 最近一次瞬态缺面的原因码（null = 从未发生）。
    /// <para>与 <see cref="LastBlockedReason"/> 分列：后者描述「帧源阻塞」，本字段描述「帧已开始合成但某张卡面暂时没画出来」。</para>
    /// </summary>
    public static string? LastTransientFaceReason => Volatile.Read(ref _lastTransientFaceReason);

    /// <summary>
    /// 记一次瞬态缺面（**唯一写者** = 帧渲染器的瞬态异常出口）。
    /// <para>为什么需要：瞬态拍在刷新契约里表现为 Unchanged，若不单独记账，持久缺面与「输入等价空闲」在健康面完全同形。</para>
    /// </summary>
    public static void RecordTransientFace(string? reason)
    {
        Interlocked.Increment(ref _transientFaceBeats);
        if (!string.IsNullOrEmpty(reason)) Volatile.Write(ref _lastTransientFaceReason, reason);
    }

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
        Interlocked.Increment(ref _cycles);
        var failure = result.Failure;
        // 失败拍没有玻璃像素证据：落定 none（而非保留上次值/默认 unknown），
        // 否则「合成过但失败」与「从未合成」不可区分，断言只能读到默认值。
        if (failure is not null) SurfaceFrameComposer.RecordGlassFidelityNone();
        Volatile.Write(ref _lastCycle, new CycleProjection(
            result.Outcome.ToString(),
            result.Delivered,
            Math.Round(result.Duration.TotalMilliseconds, 2),
            failure?.Kind ?? UnknownTokens.Dash,
            failure?.Stage ?? UnknownTokens.Dash,
            failure?.Scope ?? UnknownTokens.Dash,
            failure?.Subject is { Length: > 0 } subject ? subject : UnknownTokens.Dash,
            failure?.Detail is { Length: > 0 } detail ? detail : UnknownTokens.Dash,
            failure?.RetryClass.ToString() ?? UnknownTokens.Dash,
            result.Trigger.ToString()));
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
    /// 记一次「本拍未合成」的车道出口（**唯一写者**）。
    /// <para>按 <see cref="WorkOutcome"/> 分账而不是只记一个总数：取代/丢弃/拒绝/取消/超时/故障的处置方向完全不同
    /// （取代=有更新的票会跑；丢弃=队列策略；拒绝=准入/容量；取消=外部让位；超时=单个执行体太慢；故障=代码缺陷）。</para>
    /// </summary>
    /// <param name="outcome">车道结果分类。</param>
    /// <param name="queueMs">该票在车道里的排队耗时（毫秒；未知传 0）。</param>
    internal static void RecordComposeExit(WorkOutcome outcome, double queueMs)
    {
        switch (outcome)
        {
            case WorkOutcome.Superseded: Interlocked.Increment(ref _composeSuperseded); break;
            case WorkOutcome.Dropped: Interlocked.Increment(ref _composeDropped); break;
            case WorkOutcome.Rejected: Interlocked.Increment(ref _composeRejected); break;
            case WorkOutcome.Cancelled: Interlocked.Increment(ref _composeCanceled); break;
            case WorkOutcome.TimedOut: Interlocked.Increment(ref _composeTimedOut); break;
            case WorkOutcome.Faulted: Interlocked.Increment(ref _composeFaulted); break;
            default: return; // Completed 归 SurfaceFrameComposer.ComposeCalls，不在此账
        }

        Interlocked.Exchange(ref _composeQueueMicros, (long)Math.Round(Math.Max(0d, queueMs) * 1000.0));
    }

    /// <summary>当前已打开的帧会话视图键（null ⇒ 尚未打开）。</summary>
    public static string? SessionView => Volatile.Read(ref _sessionView);

    /// <summary>最近一次不可用原因（会话打开后清空）。</summary>
    public static string? LastBlockedReason => Volatile.Read(ref _lastBlockedReason);

    internal static void RecordSessionOpen(string view)
    {
        Volatile.Write(ref _sessionView, view);
        Volatile.Write(ref _lastBlockedReason, null);
    }

    /// <summary>
    /// 记录「最近一次失败原因」（覆盖写，不累计）。
    /// <para>public 而非 internal：调用方 <c>FrontEndDriven/Hosting/WinForms/Paint/SurfaceRefreshHost.cs</c>
    /// 与本程序集不同，internal 成员不会出现在引用程序集的成员表里（表现为 CS0117「未包含定义」）。</para>
    /// </summary>
    public static void RecordBlocked(string reason) => Volatile.Write(ref _lastBlockedReason, reason);

    /// <summary>本拍成功拿到输入/合成 ⇒ 清空阻塞原因（阻塞原因只描述「最近一次」，不是累计）。</summary>
    public static void ClearBlocked() => Volatile.Write(ref _lastBlockedReason, null);

    /// <summary>
    /// 注册载体侧明细贡献者（装配期一次；重复注册只保留第一份，避免多份账本混入同一快照）。
    /// </summary>
    /// <param name="detail">返回「字段名 → 值」的明细（键不得与健康三事实重名；返回 null 值照原样并入）。</param>
    public static void RegisterDetail(Func<IReadOnlyDictionary<string, object?>> detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (Interlocked.Exchange(ref _detailRegistered, 1) != 0) return;
        Volatile.Write(ref _detail, detail);
    }

    /// <summary>
    /// 单一健康快照（启动报告/诊断落一条可检索事实）。
    /// <para>字段 = 健康三事实 + 已注册的载体明细。返回可变字典而非匿名类型：跨程序集没有匿名类型，
    /// 且键集合可被读点按名取值（可复算）。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Snapshot()
    {
        var lastCycle = Volatile.Read(ref _lastCycle);
        var chain = PresentationChain;
        var snapshot = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            // 键名即口径：这是**合成调用次数**，不是「上过屏的帧数」（后者读 framePresented / deliveredFrames）。
            ["composeCalls"] = ComposedFrames,
            // 跳过拍与合成拍同账本两列投影：合计 = 本窗口被判定「无需重合成」的拍数，不再是第二本「新合成」账。
            ["composeSkips"] = ComposeSkips,
            // 「未打开/无阻塞」也是「无值」，与其它缺值同一占位词（不再让 null 直出到日志里，
            // 那会与「字段解析失败」「序列化漏字段」同形）。
            ["sessionView"] = SessionView ?? UnknownTokens.Dash,
            ["lastBlockedReason"] = LastBlockedReason ?? UnknownTokens.Dash,
            // 合成未发生的分出口账：0 才是「没发生」，非 0 即「本窗口确实被这条出口挡过」。
            ["composeSuperseded"] = Interlocked.Read(ref _composeSuperseded),
            ["composeDropped"] = Interlocked.Read(ref _composeDropped),
            ["composeRejected"] = Interlocked.Read(ref _composeRejected),
            ["composeCanceled"] = Interlocked.Read(ref _composeCanceled),
            ["composeTimedOut"] = Interlocked.Read(ref _composeTimedOut),
            ["composeFaulted"] = Interlocked.Read(ref _composeFaulted),
            // 「无值」唯一表达 = 占位词单源（UnknownTokens.Dash），不再用 -1 冒充。
            ["composeQueueMs"] = LastComposeQueueMs is { } queueMs ? (object)queueMs : UnknownTokens.Dash,
            // 最近一拍刷新周期的**契约结论**（RefreshCycleResult 投影）：结论/交付/耗时/失败码/触发，单源可判。
            ["cycles"] = Interlocked.Read(ref _cycles),
            ["lastCycleOutcome"] = lastCycle?.Outcome ?? UnknownTokens.Dash,
            ["lastCycleTrigger"] = lastCycle?.Trigger ?? UnknownTokens.Dash,
            ["lastCycleDelivered"] = lastCycle is { } deliveredCycle ? (object)deliveredCycle.Delivered : UnknownTokens.Dash,
            ["lastCycleDurationMs"] = lastCycle is { } timedCycle ? (object)timedCycle.DurationMs : UnknownTokens.Dash,
            ["lastCycleFailure"] = lastCycle?.Failure ?? UnknownTokens.Dash,
            // 失败载体不止原因码：阶段/范围/主体/细节/重试分类同源投影（RecordCycle 单写）。
            ["lastCycleFailureStage"] = lastCycle?.FailureStage ?? UnknownTokens.Dash,
            ["lastCycleFailureScope"] = lastCycle?.FailureScope ?? UnknownTokens.Dash,
            ["lastCycleFailureSubject"] = lastCycle?.FailureSubject ?? UnknownTokens.Dash,
            ["lastCycleFailureDetail"] = lastCycle?.FailureDetail ?? UnknownTokens.Dash,
            ["lastCycleFailureRetryClass"] = lastCycle?.FailureRetryClass ?? UnknownTokens.Dash,
            // 上屏终态：合成与交付分列，假绿（合成过 ⇒ 认为生效）在此不再成立。
            // deliveredFrames = PresentOutcomeSemantics.DeliveredDefinition（有可上屏图，非贴屏）；
            // 是否真的画到屏幕只读 paintedBlits。
            ["deliveredFrames"] = DeliveredFrames,
            ["freshDeliveredFrames"] = FreshDeliveredFrames,
            // 真实落笔：与上面两个「合成图产出」分列，回答「是否真的画到了屏幕」（口径见 RecordPaintedBlit）。
            ["paintedBlits"] = PaintedBlits,
            // 瞬态缺面：拍数与最近原因。与 lastBlockedReason 分列（帧源阻塞 ≠ 卡面暂时没画出来）。
            ["transientFaceBeats"] = TransientFaceBeats,
            ["lastTransientFaceReason"] = LastTransientFaceReason ?? UnknownTokens.Dash,
            // 阶段链事实：把「后台合成 / 上屏入口 / 上屏终态」三本独立账投影成一条可判定链路。
            // 断点阶段与原因同拍发布，判读时不再需要拿两个生产者的计数做非法比较。
            ["presentationEntries"] = chain.DownstreamCount,
            ["presentationChain"] = chain.State,
            ["presentationBreakStage"] = chain.BreakStage ?? UnknownTokens.Dash,
            ["presentationBreakReason"] = chain.BreakReason ?? UnknownTokens.Dash,
            ["lastDeliveredAgeMs"] = LastDeliveredAgeMs is { } deliveredAge ? (object)deliveredAge : UnknownTokens.Dash,
            ["deliveryState"] = DeliveryState,
            // 玻璃兑现等级：与声明档（glass）不同源；本键回答「最近一帧像素里到底有没有玻璃」。
            ["glassFidelity"] = SurfaceFrameComposer.LastGlassFidelity,
        };

        var detail = Volatile.Read(ref _detail);
        if (detail is null) return snapshot;

        foreach (var pair in detail())
        {
            // 健康三事实是唯一真源：明细不得覆盖同名键（覆盖 = 第二账本）。
            if (!snapshot.ContainsKey(pair.Key)) snapshot[pair.Key] = pair.Value;
        }

        return snapshot;
    }
}
