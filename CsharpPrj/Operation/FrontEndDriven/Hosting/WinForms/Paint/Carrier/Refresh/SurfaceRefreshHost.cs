#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;
using Common.Diagnostics;
using ContractFramework.Observability;
using ContractFramework.Runtime;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Hosting.Surface;
using FrontEndDriven.Utils;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Planning;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using FrontEndDriven.WinForms.Paint.Ports;
using FrontEndDriven.WinForms.Framework;
using FrameworkAbstractions.ComponentRegistry;
using MathematicalAlgorithms.Surface;
using Modules.Gather;
using Modules.Hardware.Scheduling;
using Modules.Threading;
using Modules.Threading.Orchestration;
using Share.Composition.AssemblyFramework;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Gather;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Engine;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using Share.SurfaceVolume;
using Strategy.SurfaceHosting;
using Strategy.SurfaceHosting.Caching;
using Strategy.SurfaceHosting.Carrier;
using Strategy.SurfaceHosting.Evidence;
using Strategy.SurfaceHosting.Metrics;
using Strategy.SurfaceHosting.Posting;
using SurfacePaint.Contracts;
using Strategy.Refresh.Core;
using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 窗口级 Surface 刷新宿主（**唯一接线点**）：把 Strategy.Refresh 的调度/退避/单飞
/// 接到窗口帧生产上。<see cref="SkinDecorator"/> 不再为每个控件建 Timer。
/// </summary>
internal sealed class SurfaceRefreshHost
{
    private static readonly ConditionalWeakTable<Form, SurfaceRefreshHost> Hosts = new();

    /// <summary>尚未挂进窗口/句柄未就绪的待挂控件（弱引用；空闲时重试一次即可解析）。</summary>
    private static readonly List<WeakReference<Control>> Pending = new();

    private static readonly ConditionalWeakTable<Control, int[]> Deferred = new();

    /// <summary>单个控件的宿主解析延迟重试上限：超限即终态放弃并上报（不再无限登记、也不再静默）。</summary>
    private const int MaxDeferredAttempts = 8;

    /// <summary>采集封送证据行的受控键（msgId，同时用作沿用拍变化必发闸的键：同一事实只用一个键）。</summary>
    private const string CaptureMarshalTimingMsgId = "surface.capture.marshal.timing";

    /// <summary>UI 投递与空闲钩子的唯一实现（L2；载体范围内不再出现裸 <c>BeginInvoke</c>/<c>Application.Idle</c>）。</summary>
    private static readonly WinFormsUiPost UiPost = WinFormsUiPost.Instance;

    private static long _ensureAttempts;
    private static long _ensureFailures;
    private static string _lastEnsureReason = "not-called";

    /// <summary>载体明细是否已注册进唯一健康快照（只注册一次）。</summary>
    private static int _healthDetailRegistered;

    private readonly Form _form;
    private readonly string _windowId;
    private readonly string _slotKey;

    /// <summary>本窗口的 Surface 运行态（**per-window 状态所有权**：呈现设置从这里读，不再读进程级静态开关）。</summary>
    private readonly SurfaceWindowState _presentationState;

    /// <summary>本窗口的视口作用域（多窗口隔离 + DPI/几何代次；写入口 = 几何事件）。</summary>
    private readonly WindowSurfaceScope _windowScope;

    /// <summary>
    /// 按窗口根取本窗口的视口作用域（未建宿主 ⇒ null：调用方回落到进程级端口）。
    /// <para>只读入口；写入仍只经本窗口宿主。</para>
    /// </summary>
    internal static IWindowSurfaceScope? ScopeOf(Form? form)
        => form is not null && Hosts.TryGetValue(form, out var host) ? host._windowScope : null;

    /// <summary>
    /// 按窗口根取本窗口的 Surface 运行态（未建宿主 ⇒ null：调用方回落到进程级端口）。
    /// <para>只读入口；写入仍只经本窗口宿主。用于页色等「无显式宿主参数」的绘制路径。</para>
    /// </summary>
    internal static SurfaceWindowState? StateOf(Form? form)
        => form is not null && Hosts.TryGetValue(form, out var host) ? host._presentationState : null;

    /// <summary>按控件解析所属窗口的运行态（控件未挂窗体 ⇒ null）。</summary>
    internal static SurfaceWindowState? StateOfControl(Control? control) => StateOf(control?.FindForm());

    /// <summary>
    /// 本窗口是否**申请**走整窗合成（申请 ≠ 接管）。
    /// <para>像素所有权由 <see cref="SurfacePresentModelMachine"/> 按实拍证据迁移；
    /// 本值只决定「是否挂整窗上屏、是否整窗失效」，不决定控件是否自绘。</para>
    /// <para>申请人 = 唯一渲染计划（<see cref="UiRenderPlanRuntime.Current"/>）；不在此缓存到第二处。</para>
    /// </summary>
    private static bool ComposedIntent => UiRenderPlanRuntime.Current.IsComposed;

    /// <summary>
    /// 当前呈现模型（<see cref="SurfacePresentModel"/> 的整型值）。
    /// <para>唯一写者是 UI 线程的上屏段回报（<see cref="ObservePresent"/>）；刷新线程只读（整窗/增量失效口径）。</para>
    /// </summary>
    private int _presentModel;

    /// <summary>进入 composed 后连续「本拍没有成功上屏」的拍数（单拍缺失是节奏，连续多拍才是真空）。</summary>
    private int _presentMissStreak;

    /// <summary>「从未计入过」的哨兵：代次与拍标识各自独立，不再用 -1 同时冒充「无快照」与「无上次帧」。</summary>
    private const long PresentMissNoGeneration = long.MinValue;

    /// <summary>上一次已计入 <see cref="_presentMissStreak"/> 的快照代次（按帧去重：同一帧内多控件各失败一次只算 1）。</summary>
    private long _presentMissGeneration = PresentMissNoGeneration;

    /// <summary>
    /// 无快照时的拍标识（本窗口上屏尝试序号）：无代次可去重时用它区分相邻拍，
    /// 使「composed 已接管但产不出快照」的连续缺失也能累计到 <see cref="PresentDeliveryMissLimit"/>。
    /// </summary>
    private long _presentMissAttempt = PresentMissNoGeneration;

    /// <summary>交付停滞阈值（拍）：连续这么多拍无一次成功上屏 ⇒ 归还自绘，不等 16.7s 的合成停滞时限。</summary>
    private const int PresentDeliveryMissLimit = 3;

    /// <summary>
    /// 就绪计时起点 = **首次合成尝试**时刻（0 = 尚未尝试）。
    /// <para>不以挂载为起点：挂载后 UI 线程可能被更长任务占住（实测 OnLoad 3807ms），期间管线没有任何
    /// 「尝试」的机会，把这段阻塞算进就绪窗口等于把「没机会」判成「不可兑现」。</para>
    /// </summary>
    private long _presentModelEpochMs;

    /// <summary>最近一次成功合成时刻（0 = 从未成功）。</summary>
    private long _lastComposeMs;

    /// <summary>
    /// 本窗口连续成功合成帧数（重入迟滞的判据载体）：成功 +1，任何缺产出帧清零。
    /// <para>回退过 legacy 之后，只有连续 <see cref="SurfacePresentModelMachine.ReentrySuccessStreak"/> 帧成功才重新接管，
    /// 否则「卡顿 → 退回 → 下一帧成功 → 再接管 → 再卡顿」会产生可见的玻璃闪烁。</para>
    /// </summary>
    private int _composeSuccessStreak;

    /// <summary>
    /// 帧推进协议（**唯一所有者**）：本窗口唯一的预算/进度/在途状态。
    /// <para>旧实现有两份补踢（上屏宿主静态 CWT + 本宿主实例），判据相同却各烧一份预算；
    /// 现在所有驱动只向本实例问一次，调度器只在本方法里出现。</para>
    /// </summary>
    private readonly SurfaceFrameAdvanceProtocol _frameAdvance = new();

    /// <summary>
    /// 帧推进调度器的生命周期令牌：窗口 Detach 即取消，禁止延迟回调在窗口销毁后继续投递。
    /// </summary>
    private readonly System.Threading.CancellationTokenSource _life = new();

    /// <summary>帧域身份（载体 id + 窗口 id）：窗口差异只体现在这里，不进入调度分支。</summary>
    private readonly FrameDomainKey _frameDomain;

    /// <summary>调度拍序号（每次询问推进协议自增；日志与后续提交物按拍对齐的口径）。</summary>
    private long _frameTickSequence;

    /// <summary>最近一次推进判定形状（decision|reason）：只在结论变化时落一行，避免 1s/200ms 刷屏。</summary>
    private string _lastAdvanceShape = string.Empty;

    /// <summary>
    /// 本拍是否还要再造一拍（**唯一判定点**）：事实全部来自交付快照 + 帧泵在途读数。
    /// <para>进入条件：声明需要背板像素；缺面 / 页场不可用 / 槽禁用 / 光学未兑现 / 有未结算回读。
    /// 停止条件由 <see cref="SurfaceFrameAdvanceProtocol"/> 统一给出（目标达成 / 连续 8 拍无进展 / 单轮 24 拍）。</para>
    /// </summary>
    private SurfaceFrameAdvanceDecision AdvanceFrame(SurfaceFrameSnapshot? snapshot)
    {
        if (snapshot is null) return SurfaceFrameAdvanceDecision.Halt;

        var tick = new FrameTickId(_frameDomain, Interlocked.Increment(ref _frameTickSequence));

        // 可见性门：载体事实由适配器读取，调度器只消费门结论（隐藏/最小化不造拍；零客户区无像素）。
        var visibility = FrameVisibilityGate.Evaluate(WinFormsTargetState.Read(_form));
        if (visibility != FrameVisibilityDecision.Allow)
        {
            _frameAdvance.Complete();
            EmitAdvance(
                tick,
                SurfaceFrameAdvanceDecision.Halt,
                visibility == FrameVisibilityDecision.Suppress ? "visibility-hidden" : "client-empty",
                facts: null,
                visibility);
            return SurfaceFrameAdvanceDecision.Halt;
        }

        // 恢复事实唯一来源 = 合成器的恢复状态（同一份事实，宿主不再从降级集合重算）。
        var recovery = _renderer.RecoveryFacts;
        var facts = new SurfaceFrameAdvanceFacts(
            DeclaresGlass: snapshot.Facts?.Glass.Spec is { EmitsBackdrop: true },
            MissingFaces: snapshot.FaceSources.MissingFaces,
            MissingSignature: snapshot.FaceSources.MissingSignature,
            Absence: snapshot.FaceSources.Absence,
            PendingRenders: SurfaceEngineFramePump.PendingRenderCount,
            // 像素是否已赶上本拍请求：面回执聚合（不是请求规格推出的兑现等级）。
            StaleFaces: snapshot.PixelFacts.StaleFaces,
            NeedsGlassRecovery: recovery.NeedsGlassRecovery,
            SlotDisabled: recovery.SlotDisabled,
            NowMs: Environment.TickCount64);

        var decision = _frameAdvance.Decide(facts, out var reason);
        EmitAdvance(tick, decision, reason, facts, visibility);

        if (decision != SurfaceFrameAdvanceDecision.Advance) return decision;

        // 唯一调度点：延迟一个节拍后走既有 MarkDirty → RefreshScheduler（单飞合并）。
        // 回读积压时退化到更长间隔，避免「提交—拒绝—发布上一帧」按常规节奏重复。
        var delayMs = facts.ReadbackBackpressured
            ? SurfaceFrameAdvanceProtocol.BackpressureIntervalMs
            : SurfaceFrameAdvanceProtocol.BeatIntervalMs;
        var form = _form;
        var life = _life.Token;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(delayMs, life).ConfigureAwait(false);
            }
            catch (System.OperationCanceledException)
            {
                _frameAdvance.Complete();
                return;
            }
            catch
            {
                // 延迟异常只可能来自进程收尾：释放闸后由下一次驱动重开，不在此静默持闸。
                _frameAdvance.Complete();
                return;
            }

            // 延迟期间窗口隐藏/销毁：本拍不造，但必须释放闸（否则后续询问恒 Hold）。
            if (!form.IsHandleCreated || !form.Visible)
            {
                _frameAdvance.Complete();
                return;
            }

            var posted = UiPost.Post(form, () =>
            {
                _frameAdvance.Complete();
                if (form.IsDisposed || !form.IsHandleCreated) return;
                SurfaceRefreshHost.MarkDirty(form, "frame-advance");
            }, "frame-advance");
            // 投递被拒 ⇒ 立即释放闸，不依赖 2000ms 在途过期（否则最长 2s 推进停滞）。
            if (!posted.Accepted) _frameAdvance.Complete();
        });
        return decision;
    }

    /// <summary>
    /// 推进判定落一行（形状变化才发；隐藏/无像素与常规判定同一出口，避免两处口径）。
    /// <para><paramref name="facts"/> 为 null ⇒ 本拍未进入采事实（可见性门已拦），字段按缺省显式给出。</para>
    /// </summary>
    private void EmitAdvance(
        FrameTickId tick,
        SurfaceFrameAdvanceDecision decision,
        string reason,
        SurfaceFrameAdvanceFacts? facts,
        FrameVisibilityDecision visibility)
    {
        var shape = decision.ToString() + "|" + reason;
        if (string.Equals(shape, _lastAdvanceShape, StringComparison.Ordinal)) return;
        _lastAdvanceShape = shape;
        FrontEndDrivenLog.Log("surface.frame.advance", new
        {
            window = _windowId,
            domain = tick.Domain.ToString(),
            tickId = tick.Sequence,
            decision = decision.ToString().ToLowerInvariant(),
            reason,
            beats = _frameAdvance.EpisodeBeats,
            noProgress = _frameAdvance.NoProgressBeats,
            budget = _frameAdvance.RemainingBudget,
            missing = facts is { } missing ? missing.MissingFaces : 0,
            signature = facts is { } signature ? signature.MissingSignature : 0,
            absence = facts is { } absence ? absence.Absence.Render() : "absent",
            pendingRenders = facts is { } pending ? pending.PendingRenders : 0,
            // 像素滞后的卡数（回执口径）；与 fidelity 不同源，不再用它冒充像素兑现。
            staleFaces = facts is { } stale ? stale.StaleFaces : 0,
            declaresGlass = facts is { } glass && glass.DeclaresGlass,
            visibility = FrameVisibilityGate.Code(visibility),
            backpressure = facts is { } pressure && pressure.ReadbackBackpressured ? "soft" : "normal",
        });
    }

    /// <summary>
    /// 向窗口的唯一推进协议问一次（上屏宿主 / 心跳共用）：返回 true = 已排队一次重采。
    /// <para>未挂载 / 无快照 ⇒ false（没有可判定的帧事实）。</para>
    /// </summary>
    internal static bool RequestFrameAdvance(Form? form)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return false;
        var snapshot = LookupSnapshot(form).Snapshot;
        return host.AdvanceFrame(snapshot) == SurfaceFrameAdvanceDecision.Advance;
    }

    /// <summary>帧账周期（毫秒）：一次 90s 运行至少产出 9 条，足以回答「造了几拍 / 跳过几拍 / 跨边界几次 / 上屏几帧」。</summary>
    private const int FrameAccountWindowMs = 10_000;

    /// <summary>
    /// 周期帧账（<c>surface.frame.account</c>）：把散落在推进协议 / 合成账本 / 帧泵 / 上屏宿主的计数
    /// 收敛成一条可对账的事实，稳态空闲时也按固定窗口落一行（不依赖「形状变化」才有输出）。
    /// <para>为什么需要：旧观测面只有形状变化才落 <c>surface.frame.advance</c>/<c>surface.frame.composed</c>，
    /// 稳态整段静默 ⇒「产生了几拍、跳过几拍」只能从日志行数反推，且合成拍与上屏拍无法对齐。</para>
    /// <para>计数口径：本行全部为**进程级累计**（<paramref name="counterScope"/> 标注），窗口身份只用于定位；
    /// 不做跨窗口归因（合成器/帧泵尚未暴露窗口身份，不得用差值假装是本窗口增量）。</para>
    /// </summary>
    /// <param name="form">窗口根（未挂载 ⇒ 无账可出）。</param>
    /// <param name="sinceMountMs">自窗口挂载的毫秒数（本行时刻，不是采样周期）。</param>
    internal static void EmitFrameAccount(Form? form, long sinceMountMs)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        if (!Common.Diagnostics.LogEmissionGate.ShouldEmit(
                "surface.frame.account|" + host._windowId, FrameAccountWindowMs)) return;
        host.EmitFrameAccountCore(sinceMountMs);
    }

    /// <summary>本窗口的周期帧账落盘体（唯一调用点 = <see cref="EmitFrameAccount"/>）。</summary>
    private void EmitFrameAccountCore(long sinceMountMs)
    {
        var present = SurfacePresentHost.FactsOf(_form);
        var composed = SurfaceFrameComposer.ComposeCalls;
        var frameDelivered = Strategy.SurfaceHosting.SurfaceFrameHealth.DeliveredFrames;
        // 本窗口的代次关联账（合成器出口 + 上屏出口两条写点；读取不参与像素决策）。
        var generations = SurfaceFrameGenerationLedger.FactsOf(_windowId);
        FrontEndDrivenLog.Log("surface.frame.account", new
        {
            window = _windowId,
            counterScope = "process",
            elapsedMs = sinceMountMs,
            // 推进协议：问了几拍、造了几拍、在途挡了几拍、停了几拍（halt = 本拍不需要再造拍）。
            advance = _frameAdvance.AdvanceDecisions,
            hold = _frameAdvance.HoldDecisions,
            halt = _frameAdvance.HaltDecisions,
            // 合成入口账：进入 / 真合成 / 输入等价跳过 / 未到记账点即退出。
            composeEntries = SurfaceFrameComposer.ComposeEntries,
            composed,
            composeSkips = SurfaceFrameComposer.ComposeSkips,
            composeAborted = SurfaceFrameComposer.ComposeAborted,
            // 帧泵账：拍数 / 卡-拍数 / 缓存命中卡数 / 真正跨边界调用数 / 跨边界提交卡数。
            pumpBeats = SurfaceEngineFramePump.BeatCalls,
            pumpCards = SurfaceEngineFramePump.CardBeats,
            pumpCacheHits = SurfaceEngineFramePump.CacheHits,
            pumpBoundaries = SurfaceEngineFramePump.PortCalls,
            pumpSubmits = SurfaceEngineFramePump.RenderRequests,
            // 上屏账：有可上屏图 / 其中新合成 / 上屏段入口 / 真实落笔 / 本窗口上屏申请。
            frameDelivered,
            freshDelivered = Strategy.SurfaceHosting.SurfaceFrameHealth.FreshDeliveredFrames,
            presentEntries = Strategy.SurfaceHosting.SurfaceFrameHealth.PresentationEntries,
            paintedBlits = Strategy.SurfaceHosting.SurfaceFrameHealth.PaintedBlits,
            presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests),
            // 合成 → 上屏差额的可对账分解：同指纹（渲染器折叠 / 交付判重）与被代际门拒绝。
            // 口径：差额只允许用**不含复用**的 freshDelivered 做减数；复用是「有图可上屏」的另一格，
            // 混进减数会让差额随复用拍数抖动（原本已交付的帧被算成新差）。
            // 名字带 process 作用域：这是**进程级累计**（composed 与 freshDelivered 均为进程静态量）。
            processComposeGap = composed - Strategy.SurfaceHosting.SurfaceFrameHealth.FreshDeliveredFrames,
            processComposeGapReused = frameDelivered
                               - Strategy.SurfaceHosting.SurfaceFrameHealth.FreshDeliveredFrames,
            // 代次关联账：回答「第 N 拍去了哪」——未闭合集合 + 最近合成/上屏代次 + 取代计数。
            composeOpen = generations.OpenCount,
            composeOpenOldest = generations.OpenOldest,
            composeOpenNewest = generations.OpenNewest,
            composeGeneration = generations.LastComposed,
            presentGeneration = generations.LastDelivered,
            composedGenerations = generations.Delivered,
            supersededGenerations = generations.Superseded,
            fingerprintSame = Strategy.SurfaceHosting.SurfaceFrameRefreshRenderer.FingerprintSameBeats
                              + DeliveryFingerprintSameCount,
            deliverySuperseded = DeliverySupersededCount,
            // 逐槽玻璃：on/off 槽数 + 关闭原因分布 + 逐槽明细（与 surface.frame.composed 同源）。
            glassOn = SurfaceFrameComposer.LastGlassSlotOn,
            glassOff = SurfaceFrameComposer.LastGlassSlotOff,
            glassOffReasons = SurfaceFrameComposer.LastGlassSlotOffReasons,
            glassSlots = SurfaceFrameComposer.LastGlassSlots,
        });

        // B0 帧阶段账：A–G 各阶段 p50/p95 + 拷贝/分配字节 + 计数器，与 surface.frame.account 同窗口同频。
        // 按窗口取走并清零（windowId 维度），不再共享进程级静态窗口。
        var stage = SurfaceFrameStageAccount.Drain(_windowId);
        if (stage.ComposeCount > 0 || stage.DeliveredCount > 0 || stage.P50IntervalMs is not null)
        {
            FrontEndDrivenLog.Log("surface.frame.timing.stage", new
            {
                window = _windowId,
                scenario = Environment.GetEnvironmentVariable("SURFACE_FRAME_SCENARIO") ?? "default",
                elapsedMs = sinceMountMs,
                generation = generations.LastComposed,
                p50IntervalMs = stage.P50IntervalMs,
                p95IntervalMs = stage.P95IntervalMs,
                p50ComposeMs = stage.P50ComposeMs,
                p95ComposeMs = stage.P95ComposeMs,
                p50UiMs = stage.P50UiMs,
                p95UiMs = stage.P95UiMs,
                p50BackdropMs = stage.P50BackdropMs,
                p95BackdropMs = stage.P95BackdropMs,
                p50BlurMs = stage.P50BlurMs,
                p95BlurMs = stage.P95BlurMs,
                p50ComposeWindowMs = stage.P50ComposeWindowMs,
                p95ComposeWindowMs = stage.P95ComposeWindowMs,
                p50PresentWindowMs = stage.P50PresentWindowMs,
                p95PresentWindowMs = stage.P95PresentWindowMs,
                p50EmulatedFaceMs = stage.P50EmulatedFaceMs,
                p95EmulatedFaceMs = stage.P95EmulatedFaceMs,
                p50PaintMs = stage.P50PaintMs,
                p95PaintMs = stage.P95PaintMs,
                // 可加集合用：paint = paintExclusive + emulatedFace（paint 是父阶段，残留为模拟面）。
                p50PaintExclusiveMs = stage.P50PaintExclusiveMs,
                p95PaintExclusiveMs = stage.P95PaintExclusiveMs,
                p50SubmitMs = stage.P50SubmitMs,
                p95SubmitMs = stage.P95SubmitMs,
                p50ReadbackMs = stage.P50ReadbackMs,
                p95ReadbackMs = stage.P95ReadbackMs,
                p50CopyMapMs = stage.P50CopyMapMs,
                p95CopyMapMs = stage.P95CopyMapMs,
                copyBytesBackdrop = stage.CopyBytesBackdrop,
                copyBytesCompose = stage.CopyBytesCompose,
                copyBytesPresent = stage.CopyBytesPresent,
                copyBytesEmulated = stage.CopyBytesEmulated,
                copyBytesReadback = stage.CopyBytesReadback,
                allocBytes = stage.AllocBytes,
                composeCount = stage.ComposeCount,
                deliveredCount = stage.DeliveredCount,
                // 窗口口径差额（本窗口 Compose − 本窗口实际上屏）；进程口径见 surface.frame.account 的 processComposeGap。
                windowComposeGap = stage.WindowComposeGap,
                degradeReasons = stage.DegradeReasons,
                droppedSamples = stage.DroppedSamples,
                emulatedFaceCount = stage.EmulatedFaceCount,
                blurCalls = stage.BlurCalls,
                blurPixels = stage.BlurPixels,
                paintControls = stage.PaintControls,
                presentWindows = stage.PresentWindows,
                presentRegions = stage.PresentRegions,
            });
        }
    }

    /// <summary>就绪超时事实是否已上报（每窗口一次）。</summary>
    private int _readyTimeoutReported;

    /// <summary>帧内容首次可用时刻（0 = 引擎尚未给出任何带内容的帧；就绪钟的重置锚点）。</summary>
    private long _frameReadyMs;

    /// <summary>「从未尝试」事实是否已上报（每窗口一次；与 ready-timeout 分列）。</summary>
    private int _neverAttemptedReported;

    /// <summary>退回 legacy 的次数（诊断：稳态 0；非 0 即「composed 曾接管却兑现不了像素」）。</summary>
    private static long _presentModelFallbacks;

    /// <summary>呈现模型来源事实是否已上报（进程内一次；每次挂控件都会进 <see cref="Ensure"/>，禁刷屏）。</summary>
    private static int _presentModelSourceReported;
    private readonly SurfaceFrameStore _store = new();
    private readonly SurfaceFrameRefreshRenderer _renderer;
    private readonly SurfaceFrameRefreshSink _sink;
    private readonly SurfaceLightRefreshSource _lightSource = new();
    private readonly SurfaceLayoutRefreshSource _layoutSource;
    private readonly WindowEvidenceEmitter _evidence;
    private readonly EvidenceDeclaration _timingEvidence;
    private readonly EvidenceDeclaration _healthEvidence;
    private readonly EvidenceDeclaration _phaseEvidence;
    private readonly EvidenceDeclaration _captureWaitEvidence;
    private readonly EvidenceDeclaration _composeThreadEvidence;
    private readonly EvidenceDeclaration _captureMarshalEvidence;
    private readonly EvidenceDeclaration _backdropEvidence;
    private readonly EvidenceDeclaration _captureTimeoutEvidence;
    private readonly EvidenceDeclaration _sourceInactiveEvidence;
    private readonly EvidenceDeclaration _pointerCoalesceEvidence;
    private RefreshService? _service;

    /// <summary>正在装配的服务（失败回滚用；成功装配后清空）。</summary>
    private RefreshService? _pendingService;
    private string? _deliveredFingerprint;


    private bool _pointerSeeded;
    private bool _attachLogged;

    /// <summary>
    /// 最近一次交付的卡**实际落笔**矩形（窗体客户区像素）：卡片消失后没有新几何，旧像素只能按它擦除。
    /// <para>为什么不是 <c>FaceBoundsDip</c>：面矩形不含轮廓越界，且「面尺寸反推」与 band 的取整不是同一份
    /// 几何（03 §3.1）；落笔矩形由卡矩形像素 + 面位图尺寸正算，band 被它完全包含。</para>
    /// </summary>
    private readonly Dictionary<string, Rectangle> _deliveredPaintedPx = new(StringComparer.Ordinal);

    /// <summary>
    /// 本拍已交付、正在被绘制的快照（单帧单代：一个 Paint 周期内所有消费方只读这一代）。
    /// <para>只由 <see cref="Deliver"/> 在交付线程换钉（随后 BeginInvoke 失效，消息队列构成发布屏障），
    /// 读方（UI 的绘制回调）不写；null ⇒ 首次交付前，回落到 store 的最新代。</para>
    /// </summary>
    private volatile SurfaceFrameSnapshot? _paintSnapshot;

    /// <summary>本 Paint 周期内各消费方实际绑定的代次（判据 C 载体；周期边界 = 换钉）。</summary>
    private readonly HashSet<long> _paintedGenerations = new();

    /// <summary>
    /// 本窗口投影尾随合并闸（作用域 = 本宿主）：窗口收口只清自己的占位，不影响其他窗口的尾随键。
    /// <para>投递仍走 <see cref="UiPost"/> 唯一入口；合并语义与 <c>WinFormsUiPost.PostTail</c> 相同。</para>
    /// </summary>
    private readonly KeyedPostGate _projectionTail = new();

    /// <summary>
    /// 本 Paint 周期内逐控件**实际落笔**顺序（键；仅逐控件路径记录）。
    /// <para>判据 A 在 legacy 路径上的载体：控件按 z 序自绘，顺序是否与声明一致只能靠实拍记录，
    /// 不能靠「排序函数写对了」自证。</para>
    /// </summary>
    private readonly List<string> _paintedOrder = new();

    private static long _mixedGenerationFrames;
    private static long _orderMismatchFrames;

    /// <summary>
    /// 最近一次交付里「落笔矩形两两相交」的卡对数（载体 z 序是否构成第二套叠放真源的判据）。
    /// <para><c>null = 本拍未作判断</c>（卡数超上界 / 尚无交付），与「相交 0 对」严格区分；
    /// 对外发布时渲染为占位词单源 <c>UnknownTokens.Dash</c>，不再用 -1 冒充。</para>
    /// </summary>
    private int? _lastPaintedOverlapPairs;

    /// <summary>
    /// 迟到聚拢通道的累计分账（**契约派生**）：拍数 = 渲染器标记本拍聚拢越界但继续；
    /// 交付数 = 这些拍里契约判定 <see cref="RefreshCycleResult.Delivered"/> 为真。
    /// <para>两个数放在一起才可判定「迟到交付而不是丢弃」：<c>beats &gt; delivered</c> 的部分是
    /// 「迟到但本拍没有新内容」，仍不是丢弃（丢弃时 beats 也不会增加）。</para>
    /// </summary>
    private long _lateGatherBeats;
    private long _lateGatherDelivered;

    /// <summary>累计「聚拢越界但仍继续」的拍数（迟到聚拢通道的使用次数）。</summary>
    private long LateGatherBeats => Interlocked.Read(ref _lateGatherBeats);

    /// <summary>累计「聚拢越界且契约判定已交付」的次数（迟到交付，不是丢弃）。</summary>
    private long LateGatherDelivered => Interlocked.Read(ref _lateGatherDelivered);

    /// <summary>本拍脏源标签（**只进日志**：不参与取数过滤，也不再作为调度器的 scope 键）。</summary>
    private string _dirtyReason = "full";

    /// <summary>
    /// 采集封送上界（E-13 的声明式形态）：到点即本拍无输入，刷新线程不再被 UI 线程按住。
    /// <para>与裸 <c>WaitOne(500)</c> 的差别：上界是显式声明（<see cref="WaitBound"/>），结果统一为
    /// <see cref="TimeoutResult{T}"/> 的 <see cref="TimeoutOutcome.Abandoned"/>，与其它封送点同一出口。</para>
    /// </summary>
    private static readonly WaitBound CaptureMarshalBound =
        WaitBound.Bounded("surface.capture.marshal.timing", CaptureMarshalTimeoutMs);

    /// <summary>连续采集超时判「帧源失活」的拍数（L3 参数；单拍有界 ≠ 整体有界）。</summary>
    private const int CaptureTimeoutStreakLimit = 3;

    /// <summary>本窗口连续采集超时拍数（成功取到输入即归零）。</summary>
    private int _captureTimeoutStreak;

    /// <summary>本窗口帧源失活裁决是否已发（同一连续段只发一次，避免逐拍刷裁决）。</summary>
    private int _frameSourceInactiveReported;

    /// <summary>
    /// T2·交付代际门：车道化后生产顺序不再等于完成顺序，UI 交付只接受单调递增代际（旧帧不得覆盖新帧）。
    /// 键 = 窗口 id（窗口关闭时 Reset，避免字典长存）。
    /// </summary>
    private readonly GenerationGate _generationGate = new();

    private static long _deliverySuperseded;

    /// <summary>「本拍快照指纹与已交付指纹相同」而不再交付的次数（进程级；周期账用它解释合成→上屏差额）。</summary>
    private static long _deliveryFingerprintSame;

    /// <summary>
    /// 本窗口的卡片几何缓存（跨线程封送的唯一数据源）：把「每帧全表同步采集」收敛为「只算脏控件」。
    /// 只在 UI 线程（控件事件 / Attach / 采集封送体内）改写，刷新线程只读 CanSkip。
    /// </summary>
    private readonly KeyedChangeCache<Control, SurfaceCardGeometry> _cards = new(card => card.Key);

    private static long _pushes;
    private static long _unchanged;
    private static long _pointerPublishes;
    private static long _pointerKicks;
    private static long _pointerSkips;
    private static long _captureMarshals;
    private static long _captureCount;
    private static long _captureSkips;
    private static long _captureDirtyControls;
    private static long _captureComputedControls;
    private static long _deltaDeliveries;
    private static long _fullDeliveries;

    private static long _invalidatedCardControls;
    private static long _invalidatedAreaPx;
    private static long _captureTimeouts;
    /// <summary>
    /// 跨线程封送**尝试**次数（= 成功 + 超时放弃）。唯一用途：让 <see cref="_captureMarshals"/>
    /// 只在成功出口 +1 时，读数不会把「两次封送都超时」显示成「从未封送」（2026-11-14 实证：
    /// captureMarshalCount=0 与 marshal_timeout×2 并存）。恒等式 <c>Attempts = Marshals + Timeouts</c> 由构造保证。
    /// </summary>
    private static long _captureMarshalAttempts;
    private static long _projectionEchoEvents;
    private static long _projectionFlushes;

    /// <summary>增量交付次数（只失效本帧变更卡 + 变更矩形；判据：静止/单卡变化时本数应占绝大多数）。</summary>
    internal static long DeltaDeliveryCount => System.Threading.Interlocked.Read(ref _deltaDeliveries);

    /// <summary>全量交付次数（首帧 / 窗口几何变化 / 无卡级增量且指纹变了：整窗体客户区失效）。</summary>
    internal static long FullDeliveryCount => System.Threading.Interlocked.Read(ref _fullDeliveries);

    /// <summary>
    /// 该窗口「present 段产出可上屏合成图」的次数（未挂载 ⇒ 0）。
    /// <para>投影自 <see cref="SurfacePresentHost.DeliveredPresentsOf"/>：交付事实只有 present 段一个写点，
    /// 刷新宿主不再维护同名第二账（旧 <c>_composedDeliveries</c> 只统计「刷新路径发起过 present 请求」，
    /// 与心跳/首次可见驱动的上屏互不包含，实测会出现 composedPresents=1 而本数 0 的矛盾）。</para>
    /// </summary>
    internal static long ComposedDeliveryCountOf(Form? form)
        => SurfacePresentHost.DeliveredPresentsOf(form);

    /// <summary>
    /// 就绪超时裁决是否已发出（唯一判决点 = <see cref="ObservePresentCore"/> 的 ready-timeout 分支）。
    /// <para>呈现心跳只读本事实决定是否落证据行；禁止再用第二个时钟（账本首合成时刻）独立重判同一裁决 ——
    /// 两个起点不同会产生同名 verdict 的两条结论（D3）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static bool ReadyTimeoutReported(Form? form)
        => form is not null && Hosts.TryGetValue(form, out var host)
            && System.Threading.Volatile.Read(ref host._readyTimeoutReported) != 0;

    /// <summary>累计被逐卡失效的控件数（判据分母：单卡变化时应为 Δ 而不是 N）。</summary>
    internal static long InvalidatedCardControlCount => System.Threading.Interlocked.Read(ref _invalidatedCardControls);

    /// <summary>累计失效像素面积（判据：增量交付的面积应远小于客户区面积 × 交付次数）。</summary>
    internal static long InvalidatedAreaPx => System.Threading.Interlocked.Read(ref _invalidatedAreaPx);

    /// <summary>Kick 被在飞一拍的重入闸挡回的次数（这些拍**不**推进已服务序号；账本在 SingleFlightPump）。</summary>
    internal static long KickSkippedCount => WindowRefreshCarrier<Form>.SkippedTotal;

    /// <summary>Kick 真正执行了调度拍的次数（判据：已服务序号只随本数推进，被挡回的拍不再记已服务）。</summary>
    internal static long KickExecutedCount => WindowRefreshCarrier<Form>.ExecutedTotal;

    /// <summary>采集封送超时次数（E-13 兜底：超时即本拍无输入并计数，不再无限等待 UI 线程）。</summary>
    internal static long CaptureTimeoutCount => System.Threading.Interlocked.Read(ref _captureTimeouts);

    /// <summary>投影期几何回声事件数（E-02 分子：投影写回的 SetBounds 触发的控件几何事件）。</summary>
    internal static long ProjectionEchoEventCount => System.Threading.Interlocked.Read(ref _projectionEchoEvents);

    /// <summary>投影回声被合并成尾随标脏的次数（E-02 分母：应远小于事件数）。</summary>
    internal static long ProjectionFlushCount => System.Threading.Interlocked.Read(ref _projectionFlushes);

    /// <summary>窗口帧推送次数（诊断；框架 UnchangedDeliveries 恒 0，故自建）。</summary>
    internal static long PushCount => System.Threading.Interlocked.Read(ref _pushes);

    /// <summary>未变化帧的交付次数（诊断；自建计数）。</summary>
    internal static long UnchangedDeliveries => System.Threading.Interlocked.Read(ref _unchanged);

    /// <summary>指针成员发布次数（A2 诊断：静止时不再增长）。</summary>
    internal static long PointerPublishCount => System.Threading.Interlocked.Read(ref _pointerPublishes);

    /// <summary>事件驱动踢拍次数（A2 诊断：静止后不再增长）。</summary>
    internal static long PointerKickCount => System.Threading.Interlocked.Read(ref _pointerKicks);

    /// <summary>
    /// 指针命中 0 卡、按设计跳过整帧标脏的次数（与 <see cref="PointerKickCount"/> 分开记账）：
    /// 读者据此区分「命中 0 卡按设计跳过」与「踢拍丢了」（publish 在涨而 kick/skip 都不涨 = 丢了）。
    /// </summary>
    internal static long PointerSkipCount => System.Threading.Interlocked.Read(ref _pointerSkips);

    /// <summary>被交付代际门拒绝的旧帧数（诊断：应恒为 0 或极小；持续增长 ⇒ 车道内并发交付失控）。</summary>
    internal static long DeliverySupersededCount => System.Threading.Interlocked.Read(ref _deliverySuperseded);

    /// <summary>因同指纹而不再交付的次数（已交付过同一像素；属良性命中，不是丢帧）。</summary>
    internal static long DeliveryFingerprintSameCount => System.Threading.Interlocked.Read(ref _deliveryFingerprintSame);

    /// <summary>
    /// 采集封送次数（本线判据）：**只在**跨线程 <c>InvokeRequired</c> 分支自增。
    /// <para>判据可失败性：若把自增放回采集函数体内（无论是否封送都 +1），该数会永远等于
    /// <see cref="CaptureCount"/>，无法证明「增量后封送变少」——即指标恒真、不可失败。</para>
    /// </summary>
    internal static long CaptureMarshalCount => System.Threading.Interlocked.Read(ref _captureMarshals);

    /// <summary>
    /// 跨线程封送尝试次数（成功 + 超时放弃，**唯一**由两个互斥出口各 +1 写入）。
    /// <para>判据：<c>CaptureMarshalAttemptCount = CaptureMarshalCount + CaptureTimeoutCount</c>；
    /// 不成立即说明有第三个写者或漏记了一个出口。</para>
    /// </summary>
    internal static long CaptureMarshalAttemptCount => System.Threading.Interlocked.Read(ref _captureMarshalAttempts);

    /// <summary>采集执行次数（含 UI 线程直采与跨线程封送），判据分母：`CaptureCount = MarshalCount + 直采次数`。</summary>
    internal static long CaptureCount => System.Threading.Interlocked.Read(ref _captureCount);

    /// <summary>
    /// 零封送复用次数（与 <see cref="CaptureCount"/> 对照：`CaptureCount + CaptureSkipCount = 采集请求数`）。
    /// </summary>
    internal static long CaptureSkipCount => System.Threading.Interlocked.Read(ref _captureSkips);

    /// <summary>累计进入封送的脏控件数（判据「每次封送处理的控件数」，应远小于窗口内卡片总数）。</summary>
    internal static long CaptureDirtyControlCount => System.Threading.Interlocked.Read(ref _captureDirtyControls);

    /// <summary>
    /// 累计真正做了 Win32 坐标换算的控件数（精确口径：增量模式下 ≈ 脏控件数，全量模式下 = 已挂控件总数）。
    /// <para>与 <see cref="CaptureMarshalCount"/> 相除即「每次封送处理的控件数」，是本线唯一的放大倍数判据。</para>
    /// </summary>
    internal static long CaptureComputedControlCount => System.Threading.Interlocked.Read(ref _captureComputedControls);

    private static int _forceFullOverride;

    /// <summary>
    /// 强制全量的**可测入口**（默认 false）：置 true 后退化为「每帧全表采集」，用于反证增量缓存确实生效。
    /// <para>它只影响采集，不改语义：全量路径与旧实现逐项等价。</para>
    /// </summary>
    internal static bool ForceFullCaptureOverride
    {
        get => System.Threading.Volatile.Read(ref _forceFullOverride) == 1;
        set => System.Threading.Volatile.Write(ref _forceFullOverride, value ? 1 : 0);
    }

    private static bool ForceFullCapture => ForceFullCaptureOverride;

    /// <summary>清零采集封送判据计数（同一进程内做「前 / 后」对照用；不影响任何运行状态）。</summary>
    internal static void ResetCaptureCounters()
    {
        System.Threading.Interlocked.Exchange(ref _captureMarshals, 0);
        System.Threading.Interlocked.Exchange(ref _captureMarshalAttempts, 0);
        System.Threading.Interlocked.Exchange(ref _captureTimeouts, 0);
        System.Threading.Interlocked.Exchange(ref _captureCount, 0);
        System.Threading.Interlocked.Exchange(ref _captureSkips, 0);
        System.Threading.Interlocked.Exchange(ref _captureDirtyControls, 0);
        System.Threading.Interlocked.Exchange(ref _captureComputedControls, 0);
    }

    /// <summary>组合根身份结论是否已上报（进程内一次；判据本身仍由守卫按需重试）。</summary>
    private static int _volumeIdentityReported;

    /// <summary>身份结论 → 原因码（原因码只从守卫结论派生，不另立词表）。</summary>
    private static string VolumeIdentityCodeOf(SurfaceVolumeIdentityOutcome outcome) => outcome switch
    {
        SurfaceVolumeIdentityOutcome.AlcSplit => "surface-volume:alc-split",
        SurfaceVolumeIdentityOutcome.ConfigurationNotShared => "surface-volume:configuration-not-shared",
        SurfaceVolumeIdentityOutcome.Verified => "surface-volume:verified",
        _ => "surface-volume:unverified",
    };

    /// <summary>
    /// 健康明细的**唯一声明表**（名称 + 声明力 + 取值）：明细与 claim-scope 都由它生成。
    /// <para>为什么合成一张表：此前「字段字典」与「claimScope 字典」是两份手写键表，新增字段时极易只改一份，
    /// 导致某个字段没有声明力（或声明力指向不存在的键）。合表后条目数 = 字段数 = claimScope 数，可对账。</para>
    /// <para>claim-scope：<c>接线</c> = 只证明回调/端口已挂上，不证明跑过；<c>实跑</c> = 证明本进程确实执行并计数；
    /// <c>正交事实</c> = 与渲染正确性无关的独立事实（身份/装配结果），不得当效果判据（<c>AX.MacroMicroSeparation</c>）。</para>
    /// </summary>
    private static readonly (string Name, ClaimScope Claim, Func<object?> Read)[] HealthDeclarations =
    {
        ("sourcesInjected", ClaimScope.Wiring,
            () => SkinDecorator.FrameGatherSource is not null && SkinDecorator.FrameModuleSource is not null),
        // 组合根身份（启动期一次）：结论与可定位明细（原因码 + 两侧 ALC/程序集）随启动报告落一条可检索事实。
        ("volumeIdentityOutcome", ClaimScope.OrthogonalFact, () => SurfaceVolumeIdentityGuard.Outcome.ToString()),
        ("volumeIdentityDetail", ClaimScope.OrthogonalFact, () => SurfaceVolumeIdentityGuard.Detail),
        // 呈现模型（申请 vs 生效）：申请值 = 唯一渲染计划的裁决结果（进程级，不随窗口缓存）；
        // 生效值 = 各窗口按实拍证据迁移后的模型。
        ("presentIntent", ClaimScope.OrthogonalFact, () => CurrentPresentIntentCode()),
        ("presentModel", ClaimScope.Executed, () => CurrentPresentModelCode()),
        ("presentModelFallbacks", ClaimScope.Executed, () => PresentModelFallbackCount),
        // 增量采集判据（静置期应：skip 随帧增长、marshal≈0、computed≈0）。
        ("captureCount", ClaimScope.Executed, () => CaptureCount),
        ("captureMarshalCount", ClaimScope.Executed, () => CaptureMarshalCount),
        // 封送两出口的分母与失败侧：0 次成功 + N 次超时 ⇒ attempts=N（不再显示成「从未封送」）。
        ("captureMarshalAttemptCount", ClaimScope.Executed, () => CaptureMarshalAttemptCount),
        ("captureTimeoutCount", ClaimScope.Executed, () => CaptureTimeoutCount),
        ("captureSkipCount", ClaimScope.Executed, () => CaptureSkipCount),
        ("captureDirtyControlCount", ClaimScope.Executed, () => CaptureDirtyControlCount),
        ("captureComputedControlCount", ClaimScope.Executed, () => CaptureComputedControlCount),
        ("pointerPublishCount", ClaimScope.Executed, () => PointerPublishCount),
        ("pointerKickCount", ClaimScope.Executed, () => PointerKickCount),
        // 交互相位踢帧：hover/down 变化是否真的推动了帧（与光斑命中分开归因）。
        ("pointerStateKickCount", ClaimScope.Executed, () => PointerStateKickCount),
        // 指针跳过账：publish 增长而 kick 不增长时，本数区分「命中 0 卡按设计跳过」与「踢拍丢了」。
        ("pointerSkipCount", ClaimScope.Executed, () => PointerSkipCount),
        // 四计数（C7）之三：板写入的帧数/格数/写后版本（唯一来源 = SurfaceFrameComposer 写入口）。
        // boardVersion = null ⇒ 本进程从未成功写板（与「版本 0」是两个事实）。
        ("boardWriteFrames", ClaimScope.Executed, () => SurfaceFrameComposer.BoardWriteFrames),
        ("boardWriteCells", ClaimScope.Executed, () => SurfaceFrameComposer.BoardWriteCells),
        ("boardVersion", ClaimScope.Executed, () => SurfaceFrameComposer.BoardVersion),
        // D8 运行期判据：缺快照页场时退回环境场景的命中数（写点 = SurfacePaintSession 的 ambientFallback 分支；
        // composed 页场生效后应停止增长）。计数必须有真实自增点，Check-SurfaceChainSingle 已守 LegacyBranchCounterWrite=1。
        ("legacyPageFieldHits", ClaimScope.Executed, () => SurfacePaintSession.LegacyPageFieldHitCount),
        // B4 运行期判据：合成落笔失败 ⇒ 回退自绘的次数（composed 生效后应停止增长；
        // 与 legacyPageFieldHits 分账：前者是「合成图贴不上」，后者是「页底降级路」）。
        ("composedPaintFallbacks", ClaimScope.Executed, () => SkinDecorator.ComposedPaintFallbackCount),
        // 合成帧「是否已产出可上屏图」的唯一进程级读数：写点 = SurfacePresentHost.EnsureComposite 的产出出口。
        // 与「刷新路径发起过 present 请求」分列：心跳/首次可见/刷新三条驱动都会走到同一个 present 段出口，
        // 因此本数不会再出现「composedPresents=1 而本数 0」的路径矛盾。
        ("deliveredFrames", ClaimScope.Executed, () => Strategy.SurfaceHosting.SurfaceFrameHealth.DeliveredFrames),
        ("freshDeliveredFrames", ClaimScope.Executed, () => Strategy.SurfaceHosting.SurfaceFrameHealth.FreshDeliveredFrames),
        // 真实落笔（blit 成功）：与「有可上屏合成图」分列，回答「是否真的画到了屏幕」。
        ("paintedBlits", ClaimScope.Executed, () => Strategy.SurfaceHosting.SurfaceFrameHealth.PaintedBlits),
        // 缺面归因（最近一次完整合成）：卡数 + 五环节分布；与 composed 行同源（SurfaceFrameComposer 出口事实）。
        ("missingFaces", ClaimScope.Executed, () => SurfaceFrameComposer.LastMissingFaces),
        ("faceAbsence", ClaimScope.Executed, () => SurfaceFrameComposer.LastFaceAbsence),
        // 采集几何 ≠ 控件当前几何的次数（唯一写者 = SurfacePresentHost.EnsureComposite 的几何判据）。
        // 与「合成调用数」正交：几何不一致拍不合成，故本数增长而 composeCalls 不增长即为「被几何门挡住」。
        ("geometryMismatches", ClaimScope.Executed, () => SurfacePresentHost.GeometryMismatchCount),
        // 合成调用数（**进程级**、跨窗口、无重置）＝ SurfaceFrameComposer.ComposeCalls；与「产出帧数」不是同一量纲。
        // 窗口累计增量走快照键 composeCallsWindow（跨重入累加），两者不同名不同义（E1/E2）。
        // 本项只补**声明力**：缺这一条时该字段在 claimScope 中不存在，读者无法判断它是「实跑」还是「接线」（R5）。
        // counterScope=process 由字段语义固定。
        ("composeCalls", ClaimScope.Executed, () => SurfaceFrameComposer.ComposeCalls),
    };

    internal static IReadOnlyDictionary<string, object?> HealthDetail()
    {
        var detail = new Dictionary<string, object?>(HealthDeclarations.Length + 1, StringComparer.Ordinal);
        var claims = new Dictionary<string, string>(HealthDeclarations.Length, StringComparer.Ordinal);
        foreach (var (name, claim, read) in HealthDeclarations)
        {
            detail[name] = read() ?? MetricAbsent.Dash;
            claims[name] = ClaimScopeText(claim);
        }

        detail["claimScope"] = claims;
        return detail;
    }

    /// <summary>声明力 → 对外词表（唯一映射；新增声明力必须在此登记）。</summary>
    private static string ClaimScopeText(ClaimScope claim) => claim switch
    {
        ClaimScope.Wiring => "接线",
        ClaimScope.Executed => "实跑",
        _ => "正交事实",
    };

    /// <summary>显示层折叠账的 source（与闸的窗口抑制分开归因；数字 = LogCollapser 实际丢弃条数）。</summary>
    private const string CollapseAccountSource = "surface.log.collapser";

    /// <summary>上次发布折叠账的 tick（<see cref="EmitCollapseAccount"/> 的窗口起点）。</summary>
    private long _lastCollapseAccountMs;

    private SurfaceRefreshHost(Form form)
    {
        _form = form;
        _windowId = SurfaceAmbient.IdOf(form);
        _frameDomain = WinFormsTargetState.DomainOf(_windowId);
        _slotKey = "surface:" + _windowId;
        _presentationState = new SurfaceWindowState(_windowId);
        _windowScope = new WindowSurfaceScope(
            _windowId,
            form.DeviceDpi,
            ClientDipOf(form),
            ((ISurfacePresentationSource)_presentationState).Current.NormalizedQuality);
        WindowSurfaceScopeRegistry.Register(_windowScope);
        _lastCollapseAccountMs = Environment.TickCount64;
        // 每窗证据出口：一事实一 msgId、一 msgId 一闸类别；折叠账按本窗口独立记账。
        _evidence = new WindowEvidenceEmitter(_windowId, SurfaceEvidenceSink.Instance);
        _timingEvidence = _evidence.Declare(SurfaceLogEmission.FrameTimingKey, GateKind.Changed);
        _healthEvidence = _evidence.Declare(SurfaceLogEmission.HealthKey, GateKind.Conclusion);
        _phaseEvidence = _evidence.Declare(SurfaceLogEmission.PhaseAccountKey, GateKind.Conclusion);
        _captureWaitEvidence = _evidence.Declare(SurfaceLogEmission.CaptureWaitKey, GateKind.Windowed);
        _composeThreadEvidence = _evidence.Declare(SurfaceLogEmission.ComposeThreadKey, GateKind.Shape);
        _captureMarshalEvidence = _evidence.Declare(CaptureMarshalTimingMsgId, GateKind.Conditional);
        _backdropEvidence = _evidence.Declare("surface.backdrop.sample", GateKind.Conditional);
        _captureTimeoutEvidence = _evidence.Declare("surface.capture.marshal_timeout.queue", GateKind.Conditional);
        _sourceInactiveEvidence = _evidence.Declare("surface.capture.source_inactive", GateKind.Conditional);
        _pointerCoalesceEvidence = _evidence.Declare(SurfaceLogEmission.PointerCoalesceKey, GateKind.Conditional);
        // 构造期不缓存「申请」：像素所有权由呈现模型状态机按证据迁移，申请值每次问唯一计划。
        _sink = new SurfaceFrameRefreshSink(Deliver);
        _renderer = new SurfaceFrameRefreshRenderer(
            _slotKey,
            CaptureInput,
            new SurfaceFrameComposer(
                WinFormsSurfacePorts.Engine ?? SurfaceEnginePort.Instance,
                WinFormsSurfacePorts.Log,
                _presentationState,
                _presentationState,
                _presentationState),
            SkinDecoratorPorts.Instance,
            SkinDecoratorPorts.Instance,
            WinFormsPointerSource.Instance,
            _presentationState);
        _layoutSource = new SurfaceLayoutRefreshSource(form);
        // 窗口几何/DPI 变化 ⇒ 全部 DIP 边界失效（缓存只能全量重算）；由 UI 线程直接告知，
        // 刷新线程不需要为了「视口是否变化」再读一次窗体属性（跨线程读 UI 属性属违规）。
        _form.SizeChanged += OnWindowGeometryChanged;
        _form.LocationChanged += OnWindowGeometryChanged;
        _form.DpiChanged += OnWindowGeometryChanged;
        _form.DpiChangedAfterParent += OnWindowGeometryChanged;
        _form.FormClosed += (_, _) => Detach();
    }

    private void OnWindowGeometryChanged(object? sender, EventArgs e)
    {
        // 先同步窗口作用域（DPI 可能随所在屏幕变化），再作废背景缓存：
        // 旧代 face 带旧 DPI 版本，跨代贴图会在混合 DPI 拖动时错位。
        _windowScope.OnDpiChanged(_form.DeviceDpi);
        _windowScope.OnResize(ClientDipOf(_form));

        // 背板版本与内容同源：窗口几何变化会改变「背后内容」的版式，立即作废背板缓存，
        // 不等 2s 节流窗（尺寸/原点虽也在键里，但内容版本是判据 D 的唯一可读证据）。
        SurfaceWindowBackdropSource.NotifyContentChanged(_form);
        _cards.MarkFull();
    }

    /// <summary>窗体客户区（DIP）：唯一换算 = <see cref="UiScale"/>（禁在调用点写 dpi/96）。</summary>
    private static SurfaceRectDip ClientDipOf(Form form)
    {
        var ui = UiScale.FromDpi(form.DeviceDpi);
        return new SurfaceRectDip(
            0f, 0f, ui.PxToDip(form.ClientSize.Width), ui.PxToDip(form.ClientSize.Height));
    }

    /// <summary>确保帧宿主启动的尝试次数（诊断；含延迟挂起）。</summary>
    internal static long EnsureAttemptCount => System.Threading.Interlocked.Read(ref _ensureAttempts);

    /// <summary>帧宿主启动失败次数（诊断；静默跳过已消除）。</summary>
    internal static long EnsureFailureCount => System.Threading.Interlocked.Read(ref _ensureFailures);

    /// <summary>最近一次宿主启动判定（ready / deferred:&lt;原因&gt; / &lt;失败原因&gt;）。</summary>
    internal static string LastEnsureReason => System.Threading.Volatile.Read(ref _lastEnsureReason);

    /// <summary>仍待窗口就绪的控件数（诊断）。</summary>
    internal static int PendingEnsureCount
    {
        get { lock (Pending) return Pending.Count; }
    }

    /// <summary>
    /// 通用帧宿主入口：控件尚未挂进窗口/句柄未就绪 ⇒ 登记延迟重试并记录原因，
    /// 不再静默空转后被永久掐断。
    /// </summary>
    internal static void EnsureFor(Control? control)
    {
        if (control is null || control.IsDisposed) return;
        System.Threading.Interlocked.Increment(ref _ensureAttempts);
        if (TryEnsureFor(control, out var reason))
        {
            ResolveDeferred(control);
            return;
        }
        Defer(control, reason);
    }

    private static bool TryEnsureFor(Control control, out string reason)
    {
        if (control.IsDisposed)
        {
            reason = "disposed";
            return false;
        }
        var form = control.FindForm();
        if (form is null)
        {
            reason = "form-missing";
            return false;
        }
        // 句柄未建也允许启动（宿主不依赖绘制句柄）；仅当已建句柄且确实跨线程时才延迟。
        if (control.IsHandleCreated && control.InvokeRequired)
        {
            reason = "off-ui-thread";
            return false;
        }
        // Ensure 返回 null 表示宿主确实没起来（原因已由 RecordEnsureFailure 记录）：
        // 旧实现忽略返回值仍返回 true ⇒ 上层把「未解析」当成「已解析」，控件永久失帧且无后续重试。
        // 底色的唯一真源落到窗口根：此后所有未声明控件继承页底色，实际像素与合成基准同源。
        SurfaceHostCompositor.EnsurePageBackground(form);
        var host = Ensure(form);
        if (host is null)
        {
            reason = LastEnsureReason is { Length: > 0 } last && last != "ready"
                ? "ensure-null:" + last
                : "ensure-null";
            return false;
        }
        MarkDirty(control, "theme");
        reason = string.Empty;
        return true;
    }

    private static void Defer(Control control, string reason)
    {
        if (!Deferred.TryGetValue(control, out var attempts))
        {
            attempts = new int[1];
            Deferred.Add(control, attempts);
            control.ParentChanged += OnDeferredControlChanged;
            control.HandleCreated += OnDeferredControlChanged;
            control.Disposed += OnDeferredControlDisposed;
            lock (Pending) Pending.Add(new WeakReference<Control>(control));
            FrontEndDrivenLog.Log("surface.frame.host_deferred", new
            {
                window = SurfaceAmbient.IdOf(control),
                type = control.GetType().Name,
                name = control.Name,
                reason,
            });
        }

        // 重试次数上限：宿主长期不可解析时终态放弃并上报，而不是每帧空闲都登记一次（无界重试 = 另一种静默）。
        // E08：计数与耗尽判定收敛到 RecordDeferredAttempt，事件/BeginInvoke/OnIdle 三条补投路径共用同一上限。
        if (!RecordDeferredAttempt(control, attempts, reason)) return;

        Volatile.Write(ref _lastEnsureReason, "deferred:" + reason);

        if (control.IsHandleCreated && !control.InvokeRequired)
        {
            // 已在句柄所属的 UI 线程：空闲时重试，覆盖「祖先稍后挂进窗口」这类叶子控件无事件的情形。
            EnsureIdleHook();
            return;
        }

        // 已在句柄所属线程之外：投递一次到 UI 线程重试（UI 线程尚无消息循环时会拒绝，交由控件事件兜底）。
        if (control.IsHandleCreated && !control.IsDisposed)
        {
            // E08：不再空 catch。投递被拒绝（消息循环不在/句柄竞态销毁）必须留下可核对的失败记录，
            // 否则「交由控件事件兜底」只是注释里的说法。
            var posted = UiPost.Post(control, () => EnsureFor(control), "ensure-retry");
            if (posted.Rejected)
                RecordEnsureFailure("begininvoke-failed:" + posted.Failure, control.FindForm(), null);
        }
    }

    /// <summary>
    /// 延迟重试计数与上限判定的**唯一入口**（E08）：Defer（登记即首试）、OnIdle（空闲补投）共用，
    /// 不存在绕过 <see cref="MaxDeferredAttempts"/> 的旁路。
    /// </summary>
    /// <returns>true = 仍可继续重试；false = 已耗尽并已出队（终态放弃，已落日志）。</returns>
    private static bool RecordDeferredAttempt(Control control, int[] attempts, string reason)
    {
        if (++attempts[0] <= MaxDeferredAttempts) return true;

        ResolveDeferred(control);
        Volatile.Write(ref _lastEnsureReason, "exhausted:" + reason);
        FrontEndDrivenLog.Log("SurfaceRefresh_defer_exhausted", new
        {
            target = $"{control.GetType().Name}:{control.Name}",
            attempts = attempts[0],
            reason,
        });
        return false;
    }

    private static void OnDeferredControlChanged(object? sender, EventArgs e)
    {
        if (sender is Control control) EnsureFor(control);
    }

    private static void OnDeferredControlDisposed(object? sender, EventArgs e)
    {
        if (sender is Control control) ResolveDeferred(control);
    }

    private static void ResolveDeferred(Control control)
    {
        if (!Deferred.Remove(control)) return;
        control.ParentChanged -= OnDeferredControlChanged;
        control.HandleCreated -= OnDeferredControlChanged;
        control.Disposed -= OnDeferredControlDisposed;
        lock (Pending)
        {
            for (var i = Pending.Count - 1; i >= 0; i--)
            {
                if (!Pending[i].TryGetTarget(out var target) || ReferenceEquals(target, control))
                    Pending.RemoveAt(i);
            }
        }
        if (PendingEnsureCount == 0) UnhookIdle();
    }

    private static void EnsureIdleHook()
    {
        // 幂等由投递端口保证：重复挂载不会产生第二份 Application.Idle 订阅。
        UiPost.HookIdle(OnIdle);
    }

    private static void UnhookIdle()
    {
        UiPost.UnhookIdle(OnIdle);
    }

    private static void OnIdle()
    {
        Control[] snapshot;
        lock (Pending)
        {
            if (Pending.Count == 0)
            {
                UnhookIdle();
                return;
            }
            var live = new List<Control>(Pending.Count);
            for (var i = Pending.Count - 1; i >= 0; i--)
            {
                if (Pending[i].TryGetTarget(out var target)) live.Add(target);
                else Pending.RemoveAt(i);
            }
            snapshot = live.ToArray();
        }

        var remaining = false;
        foreach (var control in snapshot)
        {
            if (control.IsDisposed || TryEnsureFor(control, out var reason))
            {
                ResolveDeferred(control);
                continue;
            }

            // E08：空闲补投同样计入重试上限（旧实现直接 TryEnsureFor 后继续留在队列里，等价于无界重试，
            // 让 Defer 里的上限形同虚设）。已耗尽则由 RecordDeferredAttempt 出队并落日志。
            if (!Deferred.TryGetValue(control, out var attempts))
                continue; // 事件路径已出队（注册表与弱引用队列存在短窗竞态），无可计数项
            if (!RecordDeferredAttempt(control, attempts, reason)) continue;
            remaining = true;
        }
        if (!remaining) UnhookIdle();
    }

    private static void RecordEnsureFailure(string reason, Form? form, Exception? exception)
    {
        System.Threading.Interlocked.Increment(ref _ensureFailures);
        Volatile.Write(ref _lastEnsureReason, reason);
        FrontEndDrivenLog.Log("surface.frame.host_unavailable", new
        {
            window = form is null ? string.Empty : SurfaceAmbient.IdOf(form),
            type = form?.GetType().Name ?? string.Empty,
            reason,
            exception = exception is null ? string.Empty : exception.GetType().Name + ":" + exception.Message,
        });
    }

    /// <summary>确保窗口宿主存在并起表（幂等；UI 线程调用）。失败不静默：记录原因后返回 null。</summary>
    internal static SurfaceRefreshHost? Ensure(Form? form)
    {
        if (form is null || form.IsDisposed)
        {
            RecordEnsureFailure(form is null ? "form-null" : "form-disposed", form, null);
            return null;
        }

        // 载体明细并入唯一健康快照（装配期一次；重复注册被 SurfaceFrameHealth 拒绝）。
        if (System.Threading.Interlocked.Exchange(ref _healthDetailRegistered, 1) == 0)
        {
            SurfaceFrameHealth.RegisterDetail(HealthDetail);
        }

        SurfaceLightPump.EnsureStarted(form);
        WinFormsPointerSource.Ensure(form);

        // P0-2：呈现模型的唯一来源 = Card 计划（Card 已把「声明 × 宿主事实 × 覆盖」裁决为 UiPlan）。
        // Frame 不再解析第二份声明文本：两份解析会让「计划说 composed、像素路径说 legacy」重新可能。
        // 计划不可用 ⇒ 显式 Legacy + 原因码（禁静默，也禁回落到旧解析路径）。
        var presentation = CardUiPlanHost.TryPresentation();
        SurfacePipelineMode? declaredMode = null;
        if (presentation is null)
        {
            // 计划不可用不再静默回退 Legacy，也不得从 UI 消息泵抛异常（Ensure 契约 = 失败返回 null）。
            // 统一走失败记账：原因可检索，调用方 TryEnsureFor 按 null 分支延迟重试。
            RecordEnsureFailure("ui-card-plan-unavailable:Card 计划未装载，呈现模型无事实来源", form, null);
            return null;
        }

        if (UiPipelineBootstrap.TryPublish(presentation.Plan, out var publishReason))
        {
            declaredMode = UiPipelineModeFactory.ToSurfaceMode(presentation.Plan);
        }
        else
        {
            // 进程内已发布（二次装配）：沿用同一份已发布计划，不再重算第二档。
            declaredMode = UiPipelineModeFactory.ToSurfaceMode(UiRenderPlanRuntime.Current);
            ReportPresentModelSource(publishReason);
        }

        SurfaceCompositionRoot.ConfigureIfUnset(declaredMode);

        // 组合根身份（启动期一次，不进像素路径）：引擎插件若已配置，必须与本侧读到的是同一份程序集实例。
        // 启动期不得因此中止：守卫不抛（见 SurfaceVolumeIdentityGuard），判定结果只落可见事实（进程内一次），
        // 档位保持调用前状态（默认 Legacy），窗口照常起 ——「验不了/验不过」不等于「启动失败」。
        var volumeIdentityPort = SurfaceEnginePort.TryVolumeIdentityPort();
        if (volumeIdentityPort is not null)
        {
            var identity = SurfaceVolumeIdentityGuard.VerifyOnce(volumeIdentityPort);
            if (identity is SurfaceVolumeIdentityOutcome.AlcSplit or SurfaceVolumeIdentityOutcome.ConfigurationNotShared)
            {
                if (System.Threading.Volatile.Read(ref _volumeIdentityReported) == 0
                    && System.Threading.Interlocked.Exchange(ref _volumeIdentityReported, 1) == 0)
                {
                    // 判据接收端口（非模板日志）：结论码 + 两侧 ALC/程序集随 Detail 一次落账，不随控件装配刷屏。
                    JudgmentHub.Publish(JudgmentFact.Fail(
                        "surface",
                        "volume-identity",
                        VolumeIdentityCodeOf(identity),
                        "组合根身份校验未通过，档位保持 Legacy（不阻断启动） — " + SurfaceVolumeIdentityGuard.Detail));
                }
            }
        }

        if (!Hosts.TryGetValue(form, out var host))
        {
            try
            {
                host = new SurfaceRefreshHost(form);
                Hosts.Add(form, host);
            }
            catch (Exception ex)
            {
                RecordEnsureFailure("factory-failed", form, ex);
                return null;
            }
        }

        try
        {
            host.Attach();
        }
        catch (Exception ex)
        {
            RecordEnsureFailure("attach-failed", form, ex);
            return null;
        }

        if (!host._attachLogged)
        {
            host._attachLogged = true;
            Volatile.Write(ref _lastEnsureReason, "ready");
            FrontEndDrivenLog.Log("surface.frame.host_ready", new
            {
                window = host._windowId,
                tickMs = 1000,
                uiThread = System.Environment.CurrentManagedThreadId,
                messageLoop = Application.MessageLoop,
                // 显式呈现模型：不再靠 surface-volume:verified 反推窗口走的是哪条路径。
                // intent = 申请的路径（唯一计划裁决）；model = 当前生效的像素所有者（由证据迁移）。
                presentIntent = SurfacePresentModelText.Of(ComposedIntent),
                presentModel = ((SurfacePresentModel)System.Threading.Volatile.Read(ref host._presentModel)).ToString().ToLowerInvariant(),
                // 申请档的唯一来源 = Card 计划：指纹与 Card 计划对账，禁据日志反推第二份声明。
                planFingerprint = UiRenderPlanRuntime.Current.Fingerprint,
            });
        }
        return host;
    }

    /// <summary>
    /// 呈现模型来源事实（进程内一次）：计划缺失或已发布都必须可指认，不得静默落默认档。
    /// </summary>
    /// <param name="reason">结果码（<c>card-plan-unavailable</c> / <c>card-plan-already-published</c>）。</param>
    private static void ReportPresentModelSource(string reason)
    {
        if (Interlocked.Exchange(ref _presentModelSourceReported, 1) != 0) return;

        var plan = UiRenderPlanRuntime.Current;
        FrontEndDrivenLog.Log("surface.present_model.source", new
        {
            reason,
            presentModel = plan.Pipeline.PresentModel.ToString().ToLowerInvariant(),
            planFingerprint = plan.Fingerprint,
        });
    }

    /// <summary>
    /// 探针线程级帧覆盖：探针在 <see cref="Control.DrawToBitmap"/> 期间用它自己的同步帧，
    /// 避免探针反向依赖消息泵/声明装配（只读，不写 store、不推进真实代次）。
    /// </summary>
    [ThreadStatic] private static SurfaceFrameSnapshot? t_probeSnapshot;

    /// <summary>探针覆盖是否仍处于打开状态（作用域释放后必须为 false）。</summary>
    internal static bool ProbeFrameActive => t_probeSnapshot is not null;

    /// <summary>
    /// 在当前线程打开探针帧覆盖（Dispose 恢复上一层）。
    /// <para>唯一入口只在 <see cref="SkinPixelProbe"/> 内部；不是可长期驻留的开关。</para>
    /// </summary>
    internal static IDisposable BeginProbeFrame(SurfaceFrameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var previous = t_probeSnapshot;
        t_probeSnapshot = snapshot;
        return new ProbeSnapshotScope(previous);
    }

    /// <summary>快照查找四态（E-3）：禁止用 <c>?? Empty</c> 把「无宿主」「未产出」压平。</summary>
    internal enum SurfaceSnapshotKind
    {
        /// <summary>没有窗口宿主（未 Ensure/已释放）。</summary>
        NoHost,

        /// <summary>宿主存在但尚未产出帧。</summary>
        NotProduced,

        /// <summary>有可用快照。</summary>
        Available,

        /// <summary>探针覆盖（线程级，仅探针生命周期内）。</summary>
        Probe,
    }

    /// <summary>快照查找结果（四态 + 值）。</summary>
    internal readonly record struct SurfaceSnapshotLookup(SurfaceSnapshotKind Kind, SurfaceFrameSnapshot? Snapshot);

    /// <summary>
    /// 取窗口最新快照（四态，**唯一入口**）：调用方必须按 <see cref="SurfaceSnapshotLookup.Kind"/> 分支，
    /// 不得把 NoHost/NotProduced 当作「有快照但为空」（D1：不再提供 <c>?? Empty</c> 压平重载）。
    /// </summary>
    internal static SurfaceSnapshotLookup LookupSnapshot(Form? form)
    {
        if (t_probeSnapshot is { } probe)
        {
            return new SurfaceSnapshotLookup(SurfaceSnapshotKind.Probe, probe);
        }

        if (form is null || !Hosts.TryGetValue(form, out var host))
        {
            return new SurfaceSnapshotLookup(SurfaceSnapshotKind.NoHost, null);
        }

        // 单帧单代：同一 Paint 周期内所有消费方只读**本拍已交付**的那一代（Deliver 换钉）。
        // 旧实现每个控件各自读「当时最新」（后台线程可能已发布下一代）⇒ 同屏出现两个代次的面与几何。
        var snapshot = host._paintSnapshot ?? host._store.Read(host._windowId);
        return snapshot is null
            ? new SurfaceSnapshotLookup(SurfaceSnapshotKind.NotProduced, null)
            : new SurfaceSnapshotLookup(SurfaceSnapshotKind.Available, snapshot);
    }

    /// <summary>
    /// 记录某消费方本拍实际绑定的快照代次（判据 C 的载体：一个 Paint 周期内所有卡只允许一个代次）。
    /// <para>写入点只有两个：整窗上屏（<see cref="SurfacePresentHost"/>）与逐控件贴图（<c>SkinDecorator.PaintControl</c>）。
    /// 周期边界 = <see cref="Deliver"/>：换钉时收口上一周期，集合里出现 ≥2 个代次即计一次混代。</para>
    /// </summary>
    internal static void RecordPaintedGeneration(Form? form, long generation)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        lock (host._paintedGenerations) host._paintedGenerations.Add(generation);
    }

    /// <summary>上一个 Paint 周期内出现过的快照代次数（稳态 1；&gt;1 = 同屏混代）。</summary>
    internal static int PaintedGenerationCount
    {
        get
        {
            var total = 0;
            foreach (var pair in Hosts)
            {
                lock (pair.Value._paintedGenerations) total = Math.Max(total, pair.Value._paintedGenerations.Count);
            }

            return total;
        }
    }

    /// <summary>累计「一个 Paint 周期内绑定 ≥2 个快照代次」的次数（判据 C：当前应为 0）。</summary>
    internal static long MixedGenerationFrameCount => System.Threading.Interlocked.Read(ref _mixedGenerationFrames);

    /// <summary>
    /// 记录一次逐控件落笔（键）。
    /// <para>只在控件真的画了卡面时调用；父画布 band 不算（band 已按声明序排序，不是 z 序）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="key">卡键（<c>SurfaceAmbient.IdOf</c>）。</param>
    internal static void RecordPaintedOrder(Form? form, string key)
    {
        if (form is null || string.IsNullOrEmpty(key)) return;
        if (!Hosts.TryGetValue(form, out var host)) return;
        lock (host._paintedGenerations) host._paintedOrder.Add(key);
    }

    /// <summary>
    /// 累计「卡与卡相交、且逐控件落笔序不是声明序的子序列」的周期数（判据 A 的 legacy 口径）。
    /// <para>为什么以「相交」为前提：不相交的卡先后落笔不改变任何像素，此时 z 序不承载叠放语义。
    /// 相交时才必须与 <see cref="SurfaceFrameSnapshot.OrderedKeys"/> 保持单调 —— 这条当前会红。</para>
    /// </summary>
    internal static long OrderMismatchFrameCount => System.Threading.Interlocked.Read(ref _orderMismatchFrames);

    /// <summary>
    /// 该窗口当前**生效**的呈现模型：true = 整窗合成（控件应退化为命中区）；false = 逐控件自绘。
    /// <para>宿主未建 ⇒ false（未接线的窗口走默认路径，不做任何假设）。</para>
    /// <para>这是 <see cref="SkinDecorator.Attach"/> 判定「新挂上的控件要不要接管自绘」的唯一判据：
    /// 申请 composed 但还没产出过一帧时返回 false，控件必须继续自绘。</para>
    /// </summary>
    internal static bool ComposedWindow(Form? form)
        => form is not null
           && Hosts.TryGetValue(form, out var host)
           && Volatile.Read(ref host._presentModel) == (int)SurfacePresentModel.Composed;

    /// <summary>
    /// 进程内「申请」汇总（唯一来源 = 渲染计划；无计划 ⇒ legacy）。
    /// <para>此前申请值是各窗口构造期缓存，健康明细只能遍历宿主汇总；
    /// 现在申请值是进程级裁决结果，直接读计划即可，不随「配置今天说什么」变化（计划一期只写一次）。</para>
    /// </summary>
    internal static string CurrentPresentIntentCode()
        => SurfacePresentModelText.Of(ComposedIntent);

    /// <summary>进程内生效模型汇总（任一窗口已接管 composed ⇒ composed；健康快照与用例读它）。</summary>
    internal static string CurrentPresentModelCode()
    {
        foreach (var pair in Hosts)
        {
            if (Volatile.Read(ref pair.Value._presentModel) == (int)SurfacePresentModel.Composed)
            {
                return "composed";
            }
        }

        return "legacy";
    }

    /// <summary>退回 legacy 的累计次数（诊断：稳态 0）。</summary>
    internal static long PresentModelFallbackCount => System.Threading.Interlocked.Read(ref _presentModelFallbacks);

    /// <summary>
    /// 上屏段每拍回报一次「本拍合成是否真的落笔并上屏」，是呈现模型的**唯一迁移驱动**（UI 线程）。
    /// <para>进 composed 的证据 = 成功合成过一帧（不是配置、不是身份闸、不是「计划要走」）；
    /// 退 composed 的证据 = 停滞超时（已接管却持续兑现不了像素）。</para>
    /// <para>就绪超时只留证据不迁移：那时模型本来就是 legacy，控件从未停止自绘，像素仍是完整的。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="composed">本拍是否成功合成并上屏。</param>
    internal static void ObservePresent(Form? form, bool composed)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        host.ObservePresentCore(composed);
    }

    /// <summary>
    /// 记录「首次合成尝试」时刻（就绪计时起点；UI 线程，只有第一次生效）。
    /// <para>尝试 = 进入 <c>EnsureComposite</c>（含「无宿主/无快照」的早退），不是「开始挂载」：
    /// 只有管线真的被给过机会，才能用「4s 仍无产出」判定 composed 不可兑现。</para>
    /// <para>本钟只做「有没有被给过机会」的初判；<b>真正的就绪预算从 <see cref="MarkFrameReady"/> 起算</b>
    /// ——引擎冷启动（GPU 设备/首帧）发生在呈现层之前，那段等待不是「呈现层未兑现」。</para>
    /// </summary>
    internal static void MarkPresentAttempt(Form? form)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        if (host._presentModelEpochMs == 0) host._presentModelEpochMs = Environment.TickCount64;
    }

    /// <summary>
    /// 记录「帧内容首次可用」时刻（每窗口一次）并**重置就绪钟**：就绪预算从引擎真正给出可上屏内容起算。
    /// <para>为什么必须重置：`ReadyTimeoutMs=4000` 衡量的是「有内容之后能否在预算内上屏」；
    /// 若从首次尝试起算，引擎冷启动（本次实测 device-created 晚于首拍 7s）会被计成呈现层超时，
    /// 判决落在「设备尚未创建」的时刻（Anti-ERRONEOUS-LOGIC：判据读相位早于产物相位）。</para>
    /// <para>只在该窗口第一次就绪时生效；顺带撤销已发布的一次就绪超时证据，使预熟期内的误判不粘滞。</para>
    /// </summary>
    internal static void MarkFrameReady(Form? form)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        var now = Environment.TickCount64;
        if (System.Threading.Interlocked.CompareExchange(ref host._frameReadyMs, now, 0) != 0) return;

        if (host._presentModelEpochMs != 0) host._presentModelEpochMs = now;
        System.Threading.Interlocked.Exchange(ref host._readyTimeoutReported, 0);
    }

    /// <summary>就绪窗口已流逝毫秒（0 = 尚未发生首次合成尝试 ⇒ 本判据不适用，不是「刚超时」）。</summary>
    internal static long PresentAttemptElapsedMs(Form? form)
    {
        if (form is null || !Hosts.TryGetValue(form, out var host)) return 0;
        var epoch = host._presentModelEpochMs;
        return epoch == 0 ? 0 : Environment.TickCount64 - epoch;
    }

    /// <summary>呈现尝试相位（**三态**：「未尝试」与「尝试未成功」不是同一事实，不压成 bool）。</summary>
    internal enum PresentAttemptPhase
    {
        /// <summary>挂载未到上界、尚无首次尝试（管线还没等到机会）。</summary>
        NotAttempted = 0,

        /// <summary>已有首次尝试（就绪计时已起，由 ready-timeout 判据接管）。</summary>
        Attempting = 1,

        /// <summary>超过上界仍无首次尝试：UI 线程从未给过管线机会（与「尝试后无产出」分列）。</summary>
        AttemptExpired = 2,
    }

    /// <summary>
    /// 挂载 → 首次合成尝试的上界（毫秒）：超过它仍「未尝试」即独立判据。
    /// <para>取值 = <c>2 × UiThreadHelper.MaxLegitUiStallMs</c> = 16680（不是手写拍脑袋数）：
    /// 驱动拍 1000ms，一次合法 UI 阻塞期间 tick 无法运行；最坏合法情形是「到达时一段最大阻塞在跑 +
    /// 队首还有一段」，故取 2 段（与结构写入上界「队列窗口取 2 段」同一推导）。</para>
    /// <para><b>刻意不借用</b> <see cref="UiThreadHelper.StructureWriteMarshalGiveUpMs"/>(18000)：后者回答
    /// 「结构写入何时放弃」，量纲是封送等待；本判据回答「多久没拿到执行机会」，量纲是驱动节拍。两者语义无关，
    /// 若共用整值，将来调小 marshal give-up（例如 4000）会把本判据一起拖成 9000——判据含义被静默改写而无人察觉。</para>
    /// <para>为什么必须有这条：换锚点后 ready-timeout 只回答「尝试过 4s 无产出」；若首次尝试永远不发生，
    /// 就绪判据永不成立 —— 那是把误报换成了盲区。本判据把「拿不到机会」显式化，两者互不替代。</para>
    /// </summary>
    internal const int NeverAttemptedTimeoutMs = 2 * UiThreadHelper.MaxLegitUiStallMs;

    /// <summary>
    /// 求值「挂载后是否已尝试」三态，并在**超过上界仍无尝试**时发布一次独立判据事实。
    /// <para>只对「可见 + 申请 composed」的窗口成立：隐藏窗口不尝试是合法静止，不是失活。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="mountedMs">挂载时刻（<c>TickCount64</c>）。</param>
    /// <returns>本拍相位（判据与证据共用同一判定，不各算一套）。</returns>
    internal static PresentAttemptPhase EvaluatePresentAttempt(Form? form, long mountedMs)
    {
        if (form is null) return PresentAttemptPhase.NotAttempted;

        if (!Hosts.TryGetValue(form, out var host))
        {
            // E10：无宿主账本 ≠「尝试中」。旧实现把「账本缺失」并进 Attempting，等于永不判定「从未尝试」、
            // 也永不告警——结论与事实相反。账本缺失是「未尝试」的最强形态：EnsureFor 从未执行过（或宿主已释放）。
            if (!form.Visible) return PresentAttemptPhase.NotAttempted;

            var noLedgerElapsed = Environment.TickCount64 - mountedMs;
            if (noLedgerElapsed < NeverAttemptedTimeoutMs) return PresentAttemptPhase.NotAttempted;

            if (LogEmissionGate.ShouldEmitOnce(
                    "window:" + SurfaceAmbient.IdOf(form), "surface-present-never-attempted-noledger"))
            {
                JudgmentHub.Publish(JudgmentFact.Fail(
                    "surface",
                    "present-attempt",
                    "surface-present-never-attempted",
                    $"挂载后 {noLedgerElapsed}ms 仍无宿主账本与整窗合成尝试（上界 {NeverAttemptedTimeoutMs}ms）："
                    + "该窗口从未执行过 EnsureFor（或宿主已释放），与「尝试后 4s 无产出」是两个事实",
                    JudgmentCounts.Of(("sinceMountMs", (int)noLedgerElapsed), ("timeoutMs", NeverAttemptedTimeoutMs))));
            }

            return PresentAttemptPhase.AttemptExpired;
        }

        if (host._presentModelEpochMs != 0) return PresentAttemptPhase.Attempting;
        if (!form.Visible) return PresentAttemptPhase.NotAttempted;

        var elapsed = Environment.TickCount64 - mountedMs;
        if (elapsed < NeverAttemptedTimeoutMs) return PresentAttemptPhase.NotAttempted;

        if (System.Threading.Interlocked.Exchange(ref host._neverAttemptedReported, 1) == 0)
        {
            JudgmentHub.Publish(JudgmentFact.Fail(
                "surface",
                "present-attempt",
                "surface-present-never-attempted",
                $"挂载后 {elapsed}ms 仍无任何整窗合成尝试（上界 {NeverAttemptedTimeoutMs}ms）：UI 线程从未给过管线机会"
                + "（与 surface-present-ready-timeout 的「尝试后 4s 无产出」是两个事实，互不替代）",
                JudgmentCounts.Of(("sinceMountMs", (int)elapsed), ("timeoutMs", NeverAttemptedTimeoutMs))));
        }

        return PresentAttemptPhase.AttemptExpired;
    }

    private void ObservePresentCore(bool composed)
    {
        var now = Environment.TickCount64;
        var current = (SurfacePresentModel)Volatile.Read(ref _presentModel);
        if (composed)
        {
            _lastComposeMs = now;
            _composeSuccessStreak++;
            _presentMissStreak = 0;
            _presentMissGeneration = PresentMissNoGeneration;
            _presentMissAttempt = PresentMissNoGeneration;
        }
        else
        {
            _composeSuccessStreak = 0;
            // 已接管像素所有权后连续多拍没有一次成功上屏：这是「所有权在、产能没了」的真空前兆。
            // 单帧缺失属正常节奏（引擎瞬态），连续 3 **帧**才按键；与 StallTimeoutMs 的 16.7s 分轴——
            // 后者防「合法 UI 阻塞误退」，本键防「每拍都失败却因 compose 成功时间被刷新而永不退」。
            // **按帧去重**：同一快照代次内多个 PaintFree 控件各失败一次不得叠加（计量单位=帧，不是控件落笔次数）。
            // 无快照时没有代次可用：改用本窗口「上屏尝试序号」当拍标识（同拍多控件共享，下一拍前进）。
            long missGeneration;
            long missAttempt;
            if (LookupSnapshot(_form).Snapshot is { } missSnapshot)
            {
                missGeneration = missSnapshot.Generation;
                missAttempt = PresentMissNoGeneration;
            }
            else
            {
                missGeneration = PresentMissNoGeneration;
                missAttempt = SurfacePresentHost.FactsOf(_form)?.PresentRequests ?? 0L;
            }

            if (_presentMissGeneration != missGeneration || _presentMissAttempt != missAttempt)
            {
                _presentMissStreak++;
                _presentMissGeneration = missGeneration;
                _presentMissAttempt = missAttempt;
            }
        }

        // 重入迟滞：回退过 legacy 之后，单帧成功不足以重新交出绘制权（连续成功帧数达标才接管）。
        var reentryPending = composed
            && current == SurfacePresentModel.Legacy
            && Volatile.Read(ref _presentModelFallbacks) > 0
            && _composeSuccessStreak < SurfacePresentModelMachine.ReentrySuccessStreak;

        var deliveryMissStalled = !composed
            && current == SurfacePresentModel.Composed
            && _presentMissStreak >= PresentDeliveryMissLimit;

        var evt = deliveryMissStalled
            ? SurfacePresentModelEvent.DeliveryMissed
            : composed
            ? (reentryPending
                ? SurfacePresentModelEvent.ComposeSucceededPendingReentry
                : SurfacePresentModelEvent.ComposeSucceeded)
            : current == SurfacePresentModel.Composed
                ? (now - _lastComposeMs >= SurfacePresentModelMachine.StallTimeoutMs
                    ? SurfacePresentModelEvent.Stalled
                    : SurfacePresentModelEvent.ComposeMissing)
                // 未尝试过 ⇒ 只有「缺一帧」，没有「就绪超时」：判据只在被给过机会后成立。
                : (_presentModelEpochMs != 0
                   && now - _presentModelEpochMs >= SurfacePresentModelMachine.ReadyTimeoutMs
                    ? SurfacePresentModelEvent.ReadyExpired
                    : SurfacePresentModelEvent.ComposeMissing);

        var decision = SurfacePresentModelMachine.Decide(current, evt);

        switch (decision.Transition)
        {
            case SurfacePresentModelTransition.EnterComposed:
                Volatile.Write(ref _presentModel, (int)decision.Model);
                _presentMissStreak = 0;
                // 像素所有权换了人：清空判重键，允许同一指纹在 composed 下重新上屏一次（迁移首帧不被去重挡住）。
                _deliveredFingerprint = null;
                // 像素所有权迁移：已挂控件置为「不擦底 + 不自绘」（绘制回调空转），新挂控件经 ComposedWindow 直接进入命中区。
                SkinDecorator.EnterComposedWindow(_form);
                ReportPresentModel(current, decision);
                MarkWindowDirty("present-model");
                break;

            case SurfacePresentModelTransition.FallBackLegacy:
                Volatile.Write(ref _presentModel, (int)decision.Model);
                System.Threading.Interlocked.Increment(ref _presentModelFallbacks);
                // 归还自绘：同一指纹必须在 legacy 下重新交付一次（composed 的交付不代表自绘已擦除）。
                _deliveredFingerprint = null;
                // 归还自绘：不归还就是「不擦底 + 不自绘 + 无人贴图」的三重真空（纯黑）。
                SkinDecorator.ExitComposedWindow(_form);
                ReportPresentModel(current, decision);
                JudgmentHub.Publish(JudgmentFact.Fail(
                    "surface",
                    "present-model",
                    "surface-present-model-fallback",
                    deliveryMissStalled
                        ? $"整窗合成已接管却连续 {PresentDeliveryMissLimit} 拍无一次成功上屏，像素所有权退回 legacy（控件恢复自绘）"
                        : $"整窗合成已接管却连续 {SurfacePresentModelMachine.StallTimeoutMs}ms 无产出，像素所有权退回 legacy（控件恢复自绘）"));
                MarkWindowDirty("present-model");
                break;

            case SurfacePresentModelTransition.None
                when decision.Code == SurfacePresentModelMachine.CodeReadyTimeout
                     && System.Threading.Interlocked.Exchange(ref _readyTimeoutReported, 1) == 0:
                // 从未产出过：申请作废（不接管自绘），但把事实留成可检索证据。
                // **不写迁移日志**：Transition=None ⇒ from==to，"迁移事实"会自我否定；
                // 超时的证据由本裁决 + `surface.frame.present_unfulfilled`（归因/迁移条件）承载。
                JudgmentHub.Publish(JudgmentFact.Fail(
                    "surface",
                    "present-model",
                    "surface-present-ready-timeout",
                    $"自首个可上屏帧起 {SurfacePresentModelMachine.ReadyTimeoutMs}ms 未能上屏：呈现模型暂保持 legacy（控件继续自绘）；之后若仍有成功合成仍会接管（引擎预热期不计入本预算）"));
                break;
        }
    }

    /// <summary>呈现模型迁移事实（每次迁移一条，不逐帧刷）。</summary>
    /// <param name="from">迁移前模型。</param>
    /// <param name="decision">裁决（目的态 + 原因码）。</param>
    private void ReportPresentModel(SurfacePresentModel from, SurfacePresentModelDecision decision)
    {
        // 直出，不经窗口证据折叠：迁移是「当前谁拥有像素」的唯一可检索事实，折叠掉就无法判定像素链终点。
        var present = SurfacePresentHost.FactsOf(_form);
        FrontEndDrivenLog.Log("surface.frame.present_model", new
        {
            window = _windowId,
            fromModel = from.ToString().ToLowerInvariant(),
            toModel = decision.Model.ToString().ToLowerInvariant(),
            reason = decision.Code,
            // 无账本（窗口已摘除）⇒ absent：不得把「没有账本」渲染成空交付为 0。
            emptyPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.EmptyPresents),
        });
    }

    private sealed class ProbeSnapshotScope : IDisposable
    {
        private readonly SurfaceFrameSnapshot? _previous;
        private bool _disposed;

        internal ProbeSnapshotScope(SurfaceFrameSnapshot? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            t_probeSnapshot = _previous;
        }
    }

    /// <summary>
    /// 控件几何/可见性/父链变化（UI 线程事件）：只让**该控件**下次重算卡片，并按布局源标记窗口脏。
    /// <para>这是增量采集的脏源之一：没有它，控件被布局移动后卡片仍停在旧 DIP 边界（UI 线程零封送的代价）。</para>
    /// </summary>
    internal static void MarkControlGeometry(Control? control)
    {
        if (control is null) return;
        var form = control.FindForm();
        if (form is null) return;
        if (!Hosts.TryGetValue(form, out var host)) return;
        host._cards.MarkDirty(control);
        // 投影自写回声（SetBounds → LocationChanged/SizeChanged）：控件几何确实变了（卡片要重算），
        // 但**本帧不逐事件标脏/踢拍**——累计到投影结束后的下一拍统一标一次（帧边界合并，E-02）。
        if (LayoutSubsystem.IsProjecting)
        {
            System.Threading.Interlocked.Increment(ref _projectionEchoEvents);
            host.RequestProjectionFlush();
            return;
        }
        // 几何变化 = 背板内容（非玻璃控件的像素）也可能变了：背板版本必须同拍前移，
        // 否则逐卡面会继续命中「旧位置的背景 + 旧阴影」（面键含背板版本，见 SurfaceCardFaceCache）。
        SurfaceWindowBackdropSource.NotifyContentChanged(form);
        host.MarkWindowDirty("surface-layout");
    }

    /// <summary>
    /// 坐标空间变化（画布/根控件整体平移或换尺寸）：所有已挂控件的**窗体相对**矩形同时改变。
    /// <para>为什么不能只靠控件级事件：WinForms 在祖先移动时不给孩子发 <c>LocationChanged</c>，
    /// 增量采集缓存会永久复用旧屏幕原点；几何判据随即每拍 mismatch，整窗合成停止推进，
    /// PaintFree 控件全部落笔失败（表现为大块空白、只剩边框/标题）。</para>
    /// <para>唯一调用点：布局投影改写 root/canvas 物理矩形之后
    /// （<c>LayoutProjector.CalibrateScopeRootBasis</c>）。</para>
    /// </summary>
    /// <param name="anchor">坐标空间发生变化的控件（画布根；用于定位窗口）。</param>
    internal static void MarkCoordinateSpaceChanged(Control? anchor)
    {
        if (anchor is null) return;
        var form = anchor.FindForm();
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;

        // 整窗全量重算：任何一张卡的窗体相对原点都变了，增量脏集无法表达「全体平移」。
        host._cards.MarkFull();
        SurfaceWindowBackdropSource.NotifyContentChanged(form);
        if (LayoutSubsystem.IsProjecting) host.RequestProjectionFlush();
        else host.MarkWindowDirty("surface-coordinate-space");
    }

    /// <summary>
    /// 窗口级标脏的唯一入口：卡片缓存（控件级脏）已在调用方同步收脏，这里只推调度器并踢一拍。
    /// <para><paramref name="reason"/> **只进日志**：不再作为调度器 scope 键（写侧 scope 与取数侧
    /// <c>need.Scope</c> 交集为 0，保留它等于留一个永远放行的过滤名）。</para>
    /// </summary>
    private void MarkWindowDirty(string reason)
    {
        var service = _service;
        if (service is null) return;
        System.Threading.Volatile.Write(ref _dirtyReason, reason);
        service.MarkDirty();
        Kick(service);
    }

    /// <summary>
    /// 投影窗口内合并的尾随标脏：一次投影（可能写回 N 个控件）只投一次，
    /// 由下一拍统一标脏 + 踢拍；与逐事件标脏走同一条 <see cref="MarkWindowDirty"/>。
    /// </summary>
    private void RequestProjectionFlush()
    {
        // 同键尾随合并：一次投影窗口内只投一次；占位归本宿主所有，收口只清本窗口。
        const string key = "projection-flush";
        if (!_projectionTail.TryEnter(key)) return;

        var posted = UiPost.Post(_form, () =>
        {
            try
            {
                System.Threading.Interlocked.Increment(ref _projectionFlushes);
                // 投影结束 = 本趟几何已定稿：背板内容版本同点前移（逐卡面键含它，见 SurfaceCardFaceCache）。
                SurfaceWindowBackdropSource.NotifyContentChanged(_form);
                MarkWindowDirty("projection-echo");
            }
            finally
            {
                _projectionTail.Exit(key);
            }
        }, "projection-echo");

        // 投递被拒绝（句柄销毁/无消息队列）：立即释放占位，避免该键永久停在「已在队」。
        if (!posted.Accepted) _projectionTail.Exit(key);
    }

    /// <summary>标记窗口脏（供载体事件/主题切换调用；<paramref name="reason"/> 只进日志）。</summary>
    internal static void MarkDirty(Control? control, string reason = "theme")
    {
        var form = control?.FindForm();
        if (form is null) return;
        if (!Hosts.TryGetValue(form, out var host)) return;
        // 采集缓存同步收脏：只有该控件的几何/材质槽需要重算，而不是整窗全表。
        if (control is not null) host._cards.MarkDirty(control);
        // 主题切换会换掉窗口背后的底色/材质：背板必须同源换版，否则玻璃里留着上一套主题的背景。
        if (reason == "theme") SurfaceWindowBackdropSource.NotifyContentChanged(form);
        host.MarkWindowDirty(reason);
    }

    /// <summary>绘制完成后释放更早代（幂等；借用位图仍归帧泵所有）。</summary>
    internal static void ReleaseConsumed(Control? control, SurfaceFrameSnapshot? snapshot)
    {
        if (snapshot is null) return;
        var form = control?.FindForm();
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        host._store.Release(snapshot.WindowId, snapshot.Generation);
    }

    /// <summary>整窗上屏后的释放入口（合成路径没有控件级绘制回调，故按窗体释放）。</summary>
    internal static void ReleaseConsumed(Form? form, SurfaceFrameSnapshot? snapshot)
    {
        if (snapshot is null || form is null) return;
        if (!Hosts.TryGetValue(form, out var host)) return;
        host._store.Release(snapshot.WindowId, snapshot.Generation);
    }

    private void Attach()
    {
        if (_service is not null) return;

        // 装配一次闸上提到载体壳：副作用只在首次执行；失败 ⇒ 回滚后抛出，保证「失败态 ≠ 半装配」（R2）。
        var result = _carrier.AttachOnce(_form, ApplyAttachEffects, RollbackAttachEffects);
        if (!result.Succeeded)
            throw new InvalidOperationException("attach-failed:" + result.Failure);
    }

    /// <summary>装配副作用（只在首次装配执行；顺序 = 服务 → 上屏 → 指针订阅 → 基线）。</summary>
    private void ApplyAttachEffects()
    {
        // 背景事实由真实 producer（SkinDecorator → SurfaceWindowBackdropSource）在采集后写入；
        // 这里不再登记占位（Content=null）以免冒充可用背景。
        // TickMs 是「脏集合并发节拍」，不是周期重绘源：无脏集/无在飞源时 tick 不产帧（空闲零重绘）。
        // 0/负值会被 RefreshScheduler 拒绝（见 RefreshContract），故保留 1000ms 作为合并上限。
        var service = new RefreshService(
            PushOnceAsync,
            _sink,
            options: new RefreshSchedulerOptions { TickMs = 1000 },
            diagnostics: (name, data) => FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(
                "surface.refresh", new { name, data, error = (string?)null }));
        service.RegisterRenderer(_renderer);
        service.RegisterSource(new RefreshDescriptor("surface-light", "surface-light"), _lightSource);
        service.RegisterSource(new RefreshDescriptor("surface-layout", "surface-layout"), _layoutSource);
        // 兜底轮询只回答「有没有脏」：scope 键与取数侧 need.Scope 无交集，故按全量脏登记（不再造一个恒不命中的名）。
        service.EnableIdlePolling(30_000);
        service.Attach();
        // 先登记到「装配中」槽：若后续副作用失败，回滚能拿到它；成功到最后一行才对外可见。
        _pendingService = service;

        if (ComposedIntent)
        {
            // 整窗合成**申请**：挂上屏段（它是「空上屏铺页底」的唯一责任方），但**不接管自绘**。
            // 控件保持各画各的，直到上屏段真的合成并上屏过一帧（§ 呈现模型状态机）。
            // 就绪计时**不在这里**起算：起点是首次 EnsureComposite（MarkPresentAttempt），
            // 否则挂载后 UI 被长任务占住的那段（实测 3807ms）会被算成「申请未兑现」。
            SurfacePresentHost.Attach(_form);
        }
        // 指针是事件驱动成员：输入源（应用消息过滤器）变化后发布到 registry，
        // 由 PointerRevision 去重，再 MarkDirty("pointer") + 踢一拍（复用 RefreshScheduler 的单飞，不新增第二个 Timer）。
        WinFormsPointerSource.Instance.Changed += OnPointerChanged;

        // UI 线程真实 id：Attach 只在 UI 线程发生（TryEnsureFor 对跨线程已延迟）；组合根装好时以其记录为单一来源。
        var orchestrationUiThreadId = ThreadingBridge.Orchestration?.UiThreadId ?? 0;
        _uiThreadId = orchestrationUiThreadId > 0
            ? orchestrationUiThreadId
            : System.Environment.CurrentManagedThreadId;

        // 增量基线随窗口建立：PointerPublishCount 是进程级累加，若基线留 0，新窗口首帧会把上一窗口的
        // 全部发布量记成本帧增量。renderer 是逐宿主实例，其余两个基线取它的初值（通常为 0）。
        _lastEmittedPointerPublishes = PointerPublishCount;
        _lastEmittedLateDelivered = _renderer.LateDelivered;
        _lastEmittedLateDropped = _renderer.LateDroppedByCap;

        _service = service;
        _pendingService = null;
    }

    /// <summary>装配失败回滚（与已执行副作用对称；保证「失败态 ≠ 半装配」）。</summary>
    private void RollbackAttachEffects()
    {
        WinFormsPointerSource.Instance.Changed -= OnPointerChanged;
        if (ComposedIntent) SurfacePresentHost.Detach(_form);

        var service = _pendingService;
        _pendingService = null;
        _service = null;
        if (service is null) return;

        try
        {
            service.Detach();
        }
        catch (ObjectDisposedException)
        {
            // 服务已随宿主销毁：重复摘除无意义，回滚仍视为完成。
        }
    }

    /// <summary>指针命中集「拿不到几何」的唯一编码（没有快照/没有卡）；与命中 0 张卡语义不同。</summary>
    private const int PointerGeometryUnknown = -1;

    // 指针命中的几何证据：PointerGeometryUnknown = 本拍拿不到几何（没有快照/没有卡），
    // 与「命中 0 张卡」是两个不同事实（0 是合法测量），故用同一常量在写侧与读侧表达，不再各自硬写 -1。
    private int _lastPointerHitCards = PointerGeometryUnknown;
    private int _lastPointerDirtyCards = PointerGeometryUnknown;

    /// <summary>上一次发布的悬停卡键（null = 指针不在任何卡上；相位变化的比较基准）。</summary>
    private string? _lastHoverKey;

    /// <summary>上一次发布的按下态（与 <see cref="_lastHoverKey"/> 一起构成交互相位）。</summary>
    private bool _lastHoverDown;

    /// <summary>因交互相位变化而踢帧的次数（与光斑命中踢帧分开记账）。</summary>
    private static long _pointerStateKicks;

    /// <summary>交互相位踢帧计数（resize 之外，hover/down 是否真的推动了帧，用它复算）。</summary>
    internal static long PointerStateKickCount => System.Threading.Interlocked.Read(ref _pointerStateKicks);

    /// <summary>
    /// 本拍交付耗时（毫秒）。**null = 本拍无交付**（0 是合法交付耗时，不得再用 0 冒充未知）。
    /// <para>是否「本拍有交付」的权威判据是契约字段 <see cref="RefreshCycleResult.Delivered"/>；
    /// 本字段只在契约判定为已交付时被投影（见 <c>EmitCycleTimingRow</c>），自身不承担「有没有交付」的语义。</para>
    /// </summary>
    private double? _lastDeliverMs;

    // 逐帧增量基线：上一次**已落盘** timing 行时的累计值。累计值若直接进逐帧行，空拍行会与上一帧行
    // 数值逐字相同（读成「本帧也发布了 11 次指针」）；故载荷只报「距上一条已落盘行」的增量。
    private long _lastEmittedPointerPublishes;
    private long _lastEmittedLateDelivered;
    private long _lastEmittedLateDropped;

    /// <summary>UI 线程真实 id（Attach 时在 UI 线程捕获；组合根已装配时取其记录值）。</summary>
    private int _uiThreadId;

    /// <summary>
    /// 本窗口拍序（每拍 +1，拍起点赋值）。它是「同一拍」的唯一分组键：
    /// 帧代次由合成产出，拍序由拍起点分配，两者一起构成 <see cref="FrameIdentity"/>。
    /// </summary>
    private long _pumpSeq;

    // 本拍封送计时：PushOnceAsync 每拍复位，CaptureInput 内唯一写入（成功/放弃两路写，但值只在成功态存在）。
    // 不得从 renderer 复读上一拍成功值——否则同一秒内 capture.wait 与 marshal_timeout 会互相矛盾。
    private CaptureMarshalSample _tickMarshal;

    /// <summary>
    /// 本拍封送计时（**唯一写入点 = <c>CaptureInput</c>；唯一读取点 = <c>EmitCaptureWaitEvidence</c>**）。
    /// <para>排队 / 执行两个值只在**成功封送**时存在：放弃拍的上界覆盖「排队 + 执行」且被截断，两段不可分离，
    /// 因此为 null（不可用），不以 0 冒充；放弃的代价由 <see cref="Abandoned"/> 单独表达。</para>
    /// </summary>
    private readonly record struct CaptureMarshalSample(bool Abandoned, double? QueueMs, double? ExecMs)
    {
        internal static readonly CaptureMarshalSample NotMarshaled = new(false, null, null);
    }

    /// <summary>
    /// 本拍采集侧的卡数（null = 本拍没有采集成功，**不是 0 张卡**）。
    /// <para>唯一写入点 = CaptureInput；健康行的 capturedCards 与采集行的 cards 都读它，两处不各自重算。</para>
    /// </summary>
    private int? _tickCapturedCards;

    // 指针合并闸的待处理位与计数（E-06）：合并 ≠ 丢弃，丢弃必须有自己的账。
    private static long _pointerPending;
    private static long _pointerCoalesced;
    private static long _pointerDropped;
    private static int _pointerDrainScheduled;

    /// <summary>指针事件源：合并窗口与其它限频同源（<see cref="SurfaceLogEmission"/> → LogEmissionGate）。</summary>
    private void OnPointerChanged()
    {
        if (!SurfaceLogEmission.ShouldEmit(
                SurfaceLogEmission.PointerCoalesceKey, SurfaceLogEmission.PointerCoalesceMs, _windowId))
        {
            // 合并闸关闭 ⇒ 记待处理位（尾沿补发一次），禁「丢弃但无记录」（E-06）。
            // 计数口径：coalesced = 被折进待处理位的事件数；dropped = 连补发都做不到（窗口已销毁）。
            Interlocked.Exchange(ref _pointerPending, 1);
            Interlocked.Increment(ref _pointerCoalesced);
            SchedulePointerTailDrain();
            return;
        }

        Interlocked.Exchange(ref _pointerPending, 0);
        PublishPointer();
    }

    /// <summary>
    /// 尾沿补发（一拍内多次合并 ⇒ 闸开后**恰补发一次**）：把最后位置交回消息泵，
    /// 不额外建定时器、不改刷新频率（频率仍由光钟周期与节流决定）。
    /// </summary>
    private void SchedulePointerTailDrain()
    {
        var form = _form;
        if (form.IsDisposed || !form.IsHandleCreated)
        {
            // 连消息泵都没有 ⇒ 最后一次位置确实不可达：必须记账（禁静默丢弃）。
            Interlocked.Increment(ref _pointerDropped);
            return;
        }

        if (Interlocked.Exchange(ref _pointerDrainScheduled, 1) == 1) return;

        // 统一投递入口：存活/句柄检查与异常归因由 UiPost 承担（不再裸 BeginInvoke，也不再只捕 InvalidOperationException）。
        var posted = UiPost.Post(form, DrainPointerPending, "pointer-tail");
        if (posted.Accepted) return;

        // 窗口在投递瞬间销毁/句柄重建（含 ObjectDisposed 竞态）：与上面同一事实，记账。
        Interlocked.Exchange(ref _pointerDrainScheduled, 0);
        Interlocked.Increment(ref _pointerDropped);
    }

    /// <summary>补发待处理指针（唯一消费点；无待处理位 ⇒ 零动作）。</summary>
    private void DrainPointerPending()
    {
        Interlocked.Exchange(ref _pointerDrainScheduled, 0);
        if (Interlocked.Exchange(ref _pointerPending, 0) == 0) return;
        if (_service is null || _form.IsDisposed || !_form.IsHandleCreated)
        {
            Interlocked.Increment(ref _pointerDropped);
            return;
        }

        PublishPointer();
    }

    /// <summary>被合并闸折进待处理位的指针事件数（进程级累计；可见化用，不参与判定）。</summary>
    public static long PointerCoalesced => Interlocked.Read(ref _pointerCoalesced);

    /// <summary>
    /// 指针事件**真正丢弃**的次数（进程级累计）：窗口已销毁/句柄缺失，最后位置不可达。
    /// <para>判据（E-06）：该值静止为 0 才算「不丢指针」；合并与丢弃是两件事，不得用同一计数表达。</para>
    /// </summary>
    public static long PointerDropped => Interlocked.Read(ref _pointerDropped);

    /// <summary>
    /// 发布指针成员（屏幕 DIP）+ 踢一拍。静止时 registry 以 &lt;0.5 DIP 去重，
    /// 因此不会产生新的 MarkDirty / 踢拍 / 重绘（A2 空闲零重绘）。
    /// </summary>
    private void PublishPointer()
    {
        if (_service is null || _form.IsDisposed || !_form.IsHandleCreated) return;
        PublishPointer(ReadPointerSample());
    }

    /// <summary>
    /// 指针样本的**唯一读取实现**（载体侧）。
    /// <para>四个读取点（事件发布 / 采集复用 / 交付种子 / 合成取样）都必须是同一次读取语义：
    /// 「读当前值」不等于「取样时刻」，帧像素的取样时刻由 <c>SurfacePointerComposeSample.Align</c> 在合成入口单点决定；
    /// 这里只保证读取实现唯一，避免各点各自 <c>.Read()</c> 后口径分叉。</para>
    /// </summary>
    private static SurfacePointerState ReadPointerSample() => WinFormsPointerSource.Instance.Read();

    /// <summary>把一份指针状态发布为光源成员，并踢一拍（事件驱动，无第二定时器）。</summary>
    private void PublishPointer(SurfacePointerState pointer)
    {
        var service = _service;
        if (service is null || _form.IsDisposed || !_form.IsHandleCreated) return;

        // 屏幕客户区 DIP 的唯一产出点 = SurfaceLightCarrierOrigin（算术单源 SurfaceLocMath）；
        // 调用点不再自带 `* 96.0 / dpi`（否则同一换算在三处各有一份，DPI 口径随调用点漂移）。
        var carrier = SurfaceLightCarrierOrigin.Of(_form);
        var originX = carrier.ScreenXDip;
        var originY = carrier.ScreenYDip;
        var widthDip = carrier.WidthDip;
        var heightDip = carrier.HeightDip;

        var emitter = SurfaceLightPointer.BuildPointerEmitter(pointer, originX, originY, widthDip, heightDip);
        var previousEmitter = SurfaceLightRegistry.Pointer;

        // 交互相位（悬停卡 + 按下）与光斑是两条独立的像素影响面：
        // 合成模式下控件不自绘，平台 hover/press 不产生像素，相位变化必须自己踢一帧。
        var hoverKey = HoverKeyOf(pointer);
        var down = pointer.Down && hoverKey is not null;
        var phaseChanged = !string.Equals(hoverKey, _lastHoverKey, StringComparison.Ordinal) || down != _lastHoverDown;
        _lastHoverKey = hoverKey;
        _lastHoverDown = down;
        if (phaseChanged) System.Threading.Interlocked.Increment(ref _pointerStateKicks);

        // 只增加可观测性：「开关关闭 / 指针在窗口外 ⇒ 不生产成员」的行为不变；
        // 这里把「未生产」的原因写清楚，避免与「生产了但没显示」在日志上不可区分。
        if (emitter is null)
        {
            SkinDiagnostics.RecordPointerMember(
                "winforms", "absent", PointerAbsenceDetail(pointer, widthDip, heightDip, previousEmitter is not null));
        }

        var before = SurfaceLightRegistry.PointerRevision;
        SurfaceLightRegistry.PublishPointer(emitter);
        // 静止且相位未变 ⇒ 不标脏、不踢拍；相位变化时即使光斑不变（关灯/权重 0）也必须踢。
        if (SurfaceLightRegistry.PointerRevision == before && !phaseChanged) return;

        System.Threading.Interlocked.Increment(ref _pointerPublishes);

        // 指针光确实逐卡改像素（SurfacePaintEngine.PaintSpotHighlight 用 emitter.LocalX/LocalY 落笔）。
        // 但窗口内移动时 PointerWeight 恒定，只有「光斑覆盖到的卡」像素会变 ⇒ 按命中集缩小标脏范围：
        //   命中 0 张 ⇒ 只更新光态/覆盖层，不 Kick 整帧（相位变化除外）；
        //   进入/离开窗口 ⇒ PointerWeight 0↔峰值，全部卡镜面一起变，必须整帧（不能跳）。
        if (emitter is not { } pointerEmitter)
        {
            // 无光成员（关灯/在窗外）：只有相位变化能产生像素影响。
            _lastPointerHitCards = 0;
            _lastPointerDirtyCards = 0;
        }
        else
        {
            var crossing = previousEmitter is null;
            if (!crossing)
            {
                var hits = CountPointerHitCards(in pointerEmitter, out var dirty);
                _lastPointerHitCards = hits;
                _lastPointerDirtyCards = dirty;
                // 成员已生产，但命中 0 张卡面 ⇒ 有成员、无显示：与 absent 分开记账。
                SkinDiagnostics.RecordPointerMember(
                    "winforms",
                    hits == 0 ? "unpainted" : hits == PointerGeometryUnknown ? "produced-geometry-unknown" : "painted",
                    PointerDetail(in pointerEmitter, hits, dirty));
                if (hits == 0 && !phaseChanged)
                {
                    System.Threading.Interlocked.Increment(ref _pointerSkips);
                    return;
                }
            }
            else
            {
                _lastPointerHitCards = PointerGeometryUnknown;
                _lastPointerDirtyCards = PointerGeometryUnknown;
                // 进入窗口 = 成员刚被生产；离开窗口（emitter=null）已由 absent 记账，此处不重复。
                SkinDiagnostics.RecordPointerMember(
                    "winforms", "produced",
                    PointerDetail(in pointerEmitter, hits: PointerGeometryUnknown, dirtyCards: PointerGeometryUnknown) + " transition=enter");
            }
        }

        MarkWindowDirty(phaseChanged ? "pointer-state" : "pointer");
    }

    /// <summary>
    /// 指针所在卡键（null = 不在任何卡上）：**命中语义**按控件矩形判，与光斑的"面矩形 + 半径"无关。
    /// <para>顺序取声明序里最后一张包含该点的卡（输入期没有 OrderedKeys，不做 z 排序）。</para>
    /// </summary>
    private string? HoverKeyOf(SurfacePointerState pointer)
    {
        var snapshot = _store.Read(_windowId);
        // 命中规则与合成判据共用同一实现（SurfacePointerHitState），不另写一份矩形包含。
        return SurfacePointerHitState.HoverKeyOf(SurfacePointerHitState.AreasOf(snapshot), pointer);
    }

    /// <summary>未生产指针成员的结构化原因（开关/指针位置/权重/几何；调用方给出真实取值）。</summary>
    private static string PointerAbsenceDetail(
        SurfacePointerState pointer, double widthDip, double heightDip, bool previousPresent)
    {
        var reason = !SurfaceLightPointer.PointerEnabled ? "switch-off"
            : !pointer.Inside ? "pointer-outside"
            : SurfaceLightPointer.PointerWeight <= 0f ? "weight-zero"
            : Math.Min(widthDip, heightDip) <= 0 ? "no-geometry"
            : "no-emitter";
        return FormattableString.Invariant(
            $"reason={reason} enabled={SurfaceLightPointer.PointerEnabled} inside={pointer.Inside} weight={SurfaceLightPointer.PointerWeight:F3} client={widthDip:F1}x{heightDip:F1} previous={(previousPresent ? "present" : "absent")}");
    }

    /// <summary>已生产指针成员的几何事实（权重/半径/屏幕位置/命中卡面数）。</summary>
    /// <para>卡数为负 = 无几何证据（内部哨兵），对外一律渲染成占位词 <see cref="UnknownTokens.Dash"/>：
    /// 「没算」不得以 -1 出现在日志里冒充一个数值。</para>
    private static string PointerDetail(in SurfaceLightEmitter emitter, int hits, int dirtyCards)
        => FormattableString.Invariant(
            $"weight={emitter.Weight:F3} radius={emitter.RadiusDips:F1} screen=({emitter.ScreenX:F1},{emitter.ScreenY:F1}) hitCards={CardCount(hits)} dirtyCards={CardCount(dirtyCards)}");

    /// <summary>卡数 → 日志文本：负值（无几何证据）⇒ 占位词单源。</summary>
    private static string CardCount(int count) => count < 0 ? UnknownTokens.Dash : count.ToString();

    /// <summary>
    /// 指针光斑在本帧几何下命中的卡数（0 = 不影响任何卡面像素；-1 = 无几何证据，按整帧处理）。
    /// <para>判定点 = <see cref="SurfaceComposeNecessityCriterion.TouchesFace"/>（与合成侧
    /// <c>PointerTouchesCard</c> **同一实现**：原点换算 + <see cref="SurfacePointerInfluence.Touches"/>）；
    /// 入参必须是**面矩形** <see cref="SurfaceCardFace.FaceBoundsDip"/>（卡矩形 + 材质 pad）：光斑落在 pad 上
    /// 同样改像素，用控件矩形会漏判。</para>
    /// <para><paramref name="dirtyCards"/> = 其中**真正需要重画**的非继承卡数：继承卡复用父面，父面命中即可，自身不产面。</para>
    /// </summary>
    private int CountPointerHitCards(in SurfaceLightEmitter emitter, out int dirtyCards)
    {
        dirtyCards = 0;
        var snapshot = _store.Read(_windowId);
        if (snapshot is null || snapshot.Cards.Count == 0) return PointerGeometryUnknown;

        var hits = 0;
        var dirty = 0;
        foreach (var card in snapshot.Cards.Values)
        {
            var face = card.FaceBoundsDip;
            // 面矩形缺失/零尺寸 ⇒ 无几何证据，不参与判定（与合成侧 FaceBoundsDipOf 的退化处理同源）。
            if (face.Width <= 0f || face.Height <= 0f) continue;
            if (!SurfaceComposeNecessityCriterion.TouchesFace(face, snapshot.Viewport, in emitter)) continue;
            hits++;
            if (!card.Inherited) dirty++; // 继承卡复用父面，父面命中即可。
        }

        dirtyCards = dirty;
        return hits;
    }

    /// <summary>单飞踢拍合并器（唯一账本）：请求/已服务/在飞不变量在 <see cref="SingleFlightPump"/>。</summary>
    private readonly WindowRefreshCarrier<Form> _carrier = new(WinFormsWindowCarrier.Instance);

    /// <summary>
    /// 刷新车道解析（惰性）：组合根可能晚于本宿主构造，故不缓存 null（未装配 ⇒ 每拍查一次，直到装配完成）。
    /// </summary>
    private IWorkLane? _refreshLane;
    private IWorkLane? _composeLane;

    /// <summary>
    /// 解析可用运行时：摘注册不等于回收实例，因此 Resolve 到的实例必须自查 <see cref="IThreadingRuntime.IsDisposed"/>，
    /// 否则会拿到已释放运行时、车道一律回 <c>Rejected(RuntimeDisposed)</c>。
    /// </summary>
    private static IThreadingRuntime? ResolveRuntime()
    {
        var runtime = ThreadingBridge.Orchestration ?? AppServiceProvider.Resolve<IThreadingRuntime>();
        return runtime is { IsDisposed: false } ? runtime : null;
    }

    private IWorkLane? RefreshLane => _refreshLane ??= ResolveRuntime()?.Lane(ThreadLane.Refresh);

    /// <summary>Compose 车道（仅用于窗口关闭时的合并键清理；合成提交在渲染器内）。</summary>
    private IWorkLane? ComposeLane => _composeLane ??= ResolveRuntime()?.Lane(ThreadLane.Compose);

    /// <summary>车道执行预算（悬挂护栏，不是合成预算）：Refresh 一拍正常 &lt;10s，超此值判 TimedOut 并记录。</summary>
    private const int KickExecutionBudgetMs = 30_000;

    /// <summary>
    /// 采集封送等待上限（E-13）：UI 线程超过此值仍未开始采集 ⇒ 本拍判超时（无输入 + 计数），
    /// 刷新线程不再被 UI 线程无限按住。取值 = 单拍正常合成耗时的数倍。
    /// <para>跨文件复算依赖：<c>Utils\UiThreadHelper.StructureWriteMarshalGiveUpMs</c> 的
    /// <c>CeilToSecond(2×8340 + 2×本值) = 21000</c>（本值 2000）。本常量必须保持**单一可见定义**且值不变，
    /// 否则该判据的 <c>recompute</c> 为空（<c>AX-FRAME.CriterionWellFormedness</c> 降为 ⊥）。</para>
    /// <para>为什么 2000 而不是 500：500ms 下启动/布局段（实测分段最长 8340ms）必然连续超时，
    /// 整窗合成因此从不产帧（N1）。2000 仍远小于单段合法阻塞上界，超时语义（有界等待）不变。</para>
    /// </summary>
    internal const int CaptureMarshalTimeoutMs = 2000;

    /// <summary>
    /// 事件驱动踢拍：单飞 + 尾随合并（TickAsync 本身不防重入，这里负责）。
    /// </summary>
    /// <remarks>
    /// T2：首拍提交到 **Refresh 车道**（非阻塞，线程/队列/预算归车道），不再占用 UI 线程跑 gather/compose。
    /// 车道为 <c>inline</c> 回退（<c>SURFACE_FRAME_COMPOSE_OFFLOAD=0</c> 或运行时未装配）时，保留消息泵投递：
    /// 几何事件会在渲染管线「正在应用属性」时同步触发（<c>SetBounds</c> → <c>LocationChanged</c>），
    /// 就地执行会重入同一个管线（两拍交错改 ECS/控件树）。<see cref="SingleFlightPump"/> 保证同一时刻最多一个待执行拍，
    /// 连续的几何事件只会在尾随合并里落成一帧（不是「每事件一帧」）。
    /// </remarks>
    private void Kick(RefreshService service)
    {
        // Request 同时累加请求数并尝试取得在飞权；拿不到 ⇒ 已有拍在飞，尾随合并交给它的 Release。
        if (!_carrier.RequestKick()) return;

        if (RefreshLane is { IsInline: false } lane)
        {
            _ = SubmitKickAsync(lane, service);
            return;
        }

        PostKickToMessagePump(service);
    }

    /// <summary>
    /// 旧路径：把一拍投到消息泵（失效时就地执行）。车道被拒/不可用时作为**回退**复用，
    /// 保证「车道坏了」不会让刷新静默失效。
    /// </summary>
    private void PostKickToMessagePump(RefreshService service)
    {
        // 载体端口统一裁决存活/句柄/异常；被拒（句柄销毁/无消息队列）⇒ 就地执行，刷新不静默失效。
        var posted = UiPost.Post(_form, () => _ = KickAsync(service), "kick-message-pump");
        if (posted.Accepted) return;

        _ = KickAsync(service);
    }

    /// <summary>
    /// 把一拍提交给 Refresh 车道。票据结构事实：Purpose/车道/亲和/成本/合并键/执行预算全部显式
    /// （准入按此判定，不在调用点散写策略）。单飞仍由 <see cref="SingleFlightPump"/> 持有，车道合并键只用于记账/清理。
    /// </summary>
    private async Task SubmitKickAsync(IWorkLane lane, RefreshService service)
    {
        var ticket = new WorkTicket(
            Id: "surface.refresh:" + _windowId,
            Purpose: "surface.refresh.kick",
            Lane: ThreadLane.Refresh,
            Affinity: WorkAffinity.Background,
            Cost: WorkCost.High,
            CoalesceKey: _slotKey,
            Generation: _carrier.NextGeneration(),
            ExecutionDeadline: TimeSpan.FromMilliseconds(KickExecutionBudgetMs),
            AllowDrop: true,
            CorrelationId: _windowId);

        WorkResult result;
        try
        {
            result = await lane.RunAsync(ticket, _ => new ValueTask(KickAsync(service))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(
                "surface.refresh", new { name = "lane-submit", data = (object?)null, error = ex.GetType().Name });
            _carrier.AbandonFlight();
            return;
        }

        // 车道侧的拒绝/超时/故障：KickAsync 的 finally 未执行（工作体未跑），单飞标志必须复位。
        // 拒绝（典型：第二扇窗解析到已释放车道 → Rejected/RuntimeDisposed「车道已释放」）必须**可见并回退**：
        // 只复位在飞标志会让该窗口的刷新永久静默（无日志、无出帧），这是静默失效根因。
        if (!result.Succeeded)
        {
            var laneOutcome = result.Outcome.ToString();
            var laneReason = result.Reason.ToCode();
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(
                "surface.refresh",
                new { name = "lane-unavailable", data = laneOutcome, error = laneReason });

            _carrier.AbandonFlight();
            PostKickToMessagePump(service);
        }
    }

    private async Task KickAsync(RefreshService service)
    {
        try
        {
            while (true)
            {
                var target = _carrier.Target;
                if (target == _carrier.Served) return;
                var executed = await service.TickAsync().ConfigureAwait(false);
                if (!executed)
                {
                    // 被在飞一拍的重入闸挡回：脏集仍归那一拍消费 ⇒ **不推进已服务序号**，
                    // 等它结束（同一帧边界）后立即重试，而不是等到 1s 表拍（E-05）。
                    _carrier.NoteSkipped();
                    await service.WaitForTickIdleAsync().ConfigureAwait(false);
                    continue;
                }

                _carrier.MarkServed(target);
                // R3：指针踢拍只对「本拍由指针唤醒」自增；旧实现无条件自增，指标无法证伪。
                if (string.Equals(System.Threading.Volatile.Read(ref _dirtyReason), "pointer", StringComparison.Ordinal))
                    System.Threading.Interlocked.Increment(ref _pointerKicks);
                if (_carrier.Target == target) return;
            }
        }
        catch (ObjectDisposedException)
        {
            // 窗口关闭/服务释放：静默停止。
        }
        catch (Exception ex)
        {
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(
                "surface.refresh", new { name = "pointer-kick", data = (object?)null, error = ex.GetType().Name });
        }
        finally
        {
            // 退出瞬间若又有新请求，补一次（避免最后一次指针位置等到 1s 表拍）；
            // Release 返回 true ⇒ 已重新取得在飞权，必须再跑一拍。
            if (_carrier.ReleaseFlight())
            {
                _ = KickAsync(service);
            }
        }
    }

    private async Task<bool> PushOnceAsync(IReadOnlyCollection<string>? scopes, CancellationToken ct)
    {
        if (_service is null) return false;
        var timing = SurfaceFrameTiming.Enabled;
        var cycleStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
        // 拍序在**拍起点**分配：本拍所有证据行的分组键，不受合成线程何时回写代次影响。
        var pumpSeq = Interlocked.Increment(ref _pumpSeq);
        // 每拍复位本拍事实：本拍没发生的事情不得沿用上一拍的值（交付/采集都按此口径）。
        // null = 本拍无交付（不再用 -1 哨兵；见 _lastDeliverMs 声明）。
        _lastDeliverMs = null;
        _tickMarshal = CaptureMarshalSample.NotMarshaled;
        _tickCapturedCards = null;
        // 作用域集合**不再携带名字**（写侧 scope 与取数侧 need.Scope 交集为 0），但必须保持「非 null 的空集合」：
        // 取数侧的复用判据是 `changed is not null && !changed.Contains(scope)`（GatherHub:153-155），
        // 传 null ⇒ unchanged 恒 false ⇒ 连 Reusable 的 need 也全量重求，等于把「按需重算」整条打回全量。
        // 空集合 = 明确的「本拍无作用域级变更」：Reusable 的 need 照样复用上拍快照，non-reusable 照旧重求。
        var request = new RefreshRequest(_slotKey, scopes?.ToArray() ?? Array.Empty<string>());
        var renderSerial = _renderer.RenderSerial;
        var result = await _service.ExecuteAsync(request, RefreshTrigger.Change, ct).ConfigureAwait(false);
        // 本拍是否真的走过渲染：服务层可在渲染前早退（重复拍/版本单源），此时渲染器上的
        // gatherLate/gatherOverrunMs 仍是上一拍留下的 —— 本拍证据必须按「未渲染」处理，不得当本拍事实读。
        var rendered = _renderer.RenderSerial != renderSerial;
        var gatherLate = rendered && _renderer.LastGatherLate;
        // 帧身份**只在这里绑定一次**：以下四条证据出口一律读它，禁止各自再访问渲染器的 LastGeneration
        // （合成线程回写代次会让同一次刷新在不同出口读出两个 frame 值）。
        var identity = FrameIdentity.Bind(
            _windowId,
            pumpSeq,
            rendered,
            _renderer.LastGeneration,
            produced: result.Outcome == RefreshOutcome.Changed);
        System.Threading.Interlocked.Increment(ref _pushes);
        if (result.Outcome == RefreshOutcome.Unchanged)
        {
            System.Threading.Interlocked.Increment(ref _unchanged);
        }

        // 契约结论的**唯一**消费者入口：健康快照聚合与两条证据行都从这里派生，禁止各自就地重算。
        SurfaceFrameHealth.RecordCycle(result);
        // 折叠账：显示层实际丢弃条数的唯一出口（与本拍是否合成无关，先于证据行发布）。
        EmitCollapseAccount();
        // 迟到聚拢的交付证据只能由契约盖章：本拍标记越界 ∧ 本拍契约判定已交付 ⇒ 迟到交付（不是丢弃）。
        if (gatherLate)
        {
            System.Threading.Interlocked.Increment(ref _lateGatherBeats);
            if (result.Delivered) System.Threading.Interlocked.Increment(ref _lateGatherDelivered);
        }
        EmitCycleEvidence(result, identity, cycleStarted, rendered, gatherLate);
        // 「合成在哪个线程」是低频稳定事实：独立成 1 秒窗口证据行，不塞进每帧 timing（模板禁增删占位符）。
        EmitComposeThreadEvidence(identity, rendered);
        // 采集封送等待同理：已从 gatherMs/预算里拆出，单独 1 秒窗口可读。
        EmitCaptureWaitEvidence(identity);
        // 相位账：九相位「跑了/没跑 + 为什么」的唯一低频出口（含未结账拍，见 EmitPhaseAccount）。
        EmitPhaseAccount(identity);
        return result.Outcome != RefreshOutcome.Failed;
    }

    /// <summary>
    /// 每拍证据（同一次限频判定、同一份契约结论）：
    /// <list type="bullet">
    /// <item><c>frame.pipeline.timing</c>（分段耗时；模板已发布，占位符不可增删）——
    /// <c>produced</c> / <c>trigger</c> / <c>deliverMs</c> 全部由 <see cref="RefreshCycleResult"/> 投影，禁止就地重算。</item>
    /// <item><c>frame.pipeline.health</c>（每拍结论）——**仅在失败/阻塞/迟到聚拢拍落盘**（正常拍由 timing 行承载），
    /// 保留失败场景也能看见的计数（合成交付数 / 上屏请求数 / 上屏数 / 空上屏数 / 迟到聚拢事实）。</item>
    /// </list>
    /// <para>「无值」只有一种表达：占位词单源 <see cref="UnknownTokens.Dash"/>（不再用 -1 / 0 / null / 裸 "unknown"）。</para>
    /// <para>折叠判据见「状态变化必发」类别（<see cref="SurfaceLogEmission.StateChangeBudgets"/>）：
    /// 状态快照变化 ⇒ 必发；同形空拍 ⇒ 兜底窗口折叠。Skipped/Blocked/Failed 的变化即状态变化，天然逐拍可见。</para>
    /// </summary>
    private void EmitCycleEvidence(
        RefreshCycleResult result,
        FrameIdentity identity,
        long cycleStarted,
        bool rendered,
        bool gatherLate)
    {
        var renderer = _renderer;
        var timing = SurfaceFrameTiming.Enabled;
        var trigger = DescribeTrigger(result.Trigger, result.Outcome);
        // 闸的形状只吃**结构标签**（脏源类别 + 车道），不吃 #hits/#dirty 计数：
        // 计数逐拍变，进签名等于每拍必发（本份日志 29 对 timing/health 行即此）。落盘仍用完整 trigger。
        var triggerKind = DescribeTriggerKind(result.Trigger);
        var outcome = OutcomeCode(result.Outcome);
        var produced = identity.Produced;
        // 折叠判据由「状态变化必发」类别承担（SurfaceLogEmission.StateChangeBudgets）：结构快照变化 ⇒ 必发，
        // 同形 ⇒ 兜底窗口（1s）+ 拍级总量上限折叠。慢帧的分段成本由 compose.segments（过阈必发）承载，
        // 不再靠「每拍两行」暗示——代次进快照会让 1s 兜底永不生效。
        // 「本拍合成过」的唯一编码是渲染器的 LastComposedThisBeat（逐拍复位；合成身份不是耗时，
        // 关掉计时刻度也必须可判）。判据不得读 LastGeneration：代次只在新内容成立时才赋值，
        // 会把「跑了但输入等价」读成「没跑」，且它由合成线程回写，与拍边界不同步。
        var composeRan = rendered && renderer.LastComposedThisBeat;
        // 状态快照（**类别判据**，不在调用点比较）：
        //   合成过 ⇒ composeRan=1（**不含代次**：代次是测量值，逐拍推进 ⇒ 进快照等于每拍必发）；
        //   空拍（未产出/未合成/未交付）同形 ⇒ 由兜底窗口折叠成每秒一条。
        var state = string.Join(
            "|",
            outcome,
            triggerKind,
            result.Delivered ? "1" : "0",
            composeRan ? "1" : "0");

        _evidence.EmitShapeRows(_timingEvidence, state, emptySuppressed =>
        {
            // 指针事件合并的计数是事件级的，不是日志抑制：不再落 surface.log.suppressed（那是「抑制器自述」），
            // 改由独立 Debug 键承载——默认级别下不可见，排查指针跟手时单独打开；TH-23：计数仍有载体。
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

            // 帧周期只测一次：timing 与 health 同源取同一值（两处各自起止计时会让同一次周期永远差几毫秒）。
            var cycleMs = Math.Round(SurfaceFrameTiming.ElapsedMs(cycleStarted), 2);
            // 一拍账（G4）：本拍全部证据字段在此一次取齐；发射器只做模板投影，不再各自判「本拍有没有帧」。
            var deliverMs = result.Delivered && _lastDeliverMs is { } delivered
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
                _tickCapturedCards,
                emptySuppressed);

            if (timing)
            {
                EmitCycleTimingRow(report);
            }

            if (ShouldEmitHealthRow(result, gatherLate))
                EmitCycleHealthRow(report, triggerKind, composeRan);
        });
    }

    /// <summary>
    /// 健康行只在**结论异常**时落盘：失败/阻塞拍、或本拍迟到聚拢。
    /// <para>它与 timing 同拍同源且共用一次放行判定；正常拍的分段、触发与结论已由 timing 行承载，
    /// 逐拍再发一遍同一事实只是第二份字节。模板占位符不可增删（L2：已发布模板占位符集合不可变），
    /// 故保留同一 msgId，只收缩发射条件；失败原因、迟到计数与上屏账仍在异常拍完整可见。</para>
    /// </summary>
    private static bool ShouldEmitHealthRow(RefreshCycleResult result, bool gatherLate)
        => gatherLate
           || result.Failure is not null
           || result.Outcome is RefreshOutcome.Failed or RefreshOutcome.Blocked;

    /// <summary>
    /// 分段耗时行（模板已发布：占位符集合不可增删；新增字段一律新开 msgId）。
    /// <para>本行所有「有没有发生」的判据都来自契约或渲染器的显式三态（null = 未执行），
    /// 不再由 0 反推「没走这段」。</para>
    /// </summary>
    private void EmitCycleTimingRow(FrameBeatReport report)
    {
        // 本行只做模板投影：本拍是否走渲染、某个分段有没有值，均由 report 一次取齐（G4）。
        // 指针/迟到计数的增量只在**真正落盘**时推进基线（被折叠的拍不推进，否则增量会丢）。
        FrontEndDrivenLog.Log("frame.pipeline.timing", new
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
            pointerPublishesDelta = TakeDelta(PointerPublishCount, ref _lastEmittedPointerPublishes),
            lateDeliveredDelta = TakeDelta(_renderer.LateDelivered, ref _lastEmittedLateDelivered),
            lateDroppedDelta = TakeDelta(_renderer.LateDroppedByCap, ref _lastEmittedLateDropped),
            emptySuppressed = report.EmptySuppressed,
        });
    }

    /// <summary>
    /// 每拍健康行（<c>frame.pipeline.health</c>）：**只投影 <see cref="RefreshCycleResult"/> 与本拍实测事实**，
    /// 让「失败拍」与「空闲拍」在观测面可区分（前者 outcome/trigger/failure 不同形）。
    /// <para>走<b>结论闸</b>：结论键 = 结果|触发类别|失败码|交付|合成是否跑。耗时、命中数与脏控件数
    /// 逐拍变，进键即「每拍新结论」，闸退化为直通（原实现即此）；被折叠条数按
    /// <c>surface.log.suppressed</c> 回填，发生量不丢。</para>
    /// </summary>
    /// <param name="triggerKind">触发类别的结构标签（不含 #hits/#dirty 计数）。</param>
    /// <param name="composeRan">本拍是否真合成过（合成身份，不含代次）。</param>
    private void EmitCycleHealthRow(FrameBeatReport report, string triggerKind, bool composeRan)
    {
        // 呈现账按**本窗口**读：进程累计按窗口发布会把其它窗口的量算进来（单窗口读数不可复算）。
        // 与帧账分层：present* 是窗口事实（无帧也成立），其余计数是帧账事实（无帧 ⇒ 占位词）。
        var present = SurfacePresentHost.FactsOf(_form);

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
            // 派发 = 帧交付到了上屏段；与「上屏段真的贴出像素」(framePresented) 是两个事实。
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
            // 帧账计数：无帧 ⇒ 占位词（G4 不变量，不再出现「帧不存在却有累计计数」）。
            lateGatherBeats = report.FrameScoped(LateGatherBeats),
            lateGatherDelivered = report.FrameScoped(LateGatherDelivered),
            // 本窗口上屏 = 账本的「合成 + 复用」（唯一账本派生；不再是刷新路径私有计数）。
            framePresented = SurfacePresentHost.PresentCounterText.Of(present, x => x.Delivered),
            presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests),
            composedPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.ComposedPresents),
            // 空交付拆成四条互斥出口：两次空交付必须能定位到具体断点，不再只给一个和。
            emptyNoHost = SurfacePresentHost.PresentCounterText.Of(present, x => x.Ledger.EmptyNoHost),
            emptyNoSnapshot = SurfacePresentHost.PresentCounterText.Of(present, x => x.Ledger.EmptyNoSnapshot),
            emptyNoContent = SurfacePresentHost.PresentCounterText.Of(present, x => x.Ledger.EmptyNoContent),
            emptyGeometryMismatch = SurfacePresentHost.PresentCounterText.Of(present, x => x.Ledger.EmptyGeometryMismatch),
            emptyNoClient = SurfacePresentHost.PresentCounterText.Of(present, x => x.Ledger.EmptyNoClient),
            // 采集侧卡数：唯一来源 = 本拍采集通道写入的 _tickCapturedCards（无采集 ⇒ 占位词，不冒充 0 张卡）。
            capturedCards = report.CapturedCardCount(),
        });
    }

    /// <summary>测量值 → 载荷值：未执行 ⇒ 占位词（<see cref="UnknownTokens.Dash"/>），执行过 ⇒ 数值（0 是合法值）。</summary>
    private static object Measurement(long? value) => value is { } known ? (object)known : UnknownTokens.Dash;

    private static object Measurement(int? value) => value is { } known ? (object)known : UnknownTokens.Dash;

    private static object Milliseconds(double? value)
        => value is { } known ? (object)Math.Round(known, 2) : UnknownTokens.Dash;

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

    /// <summary>
    /// 把累计计数换算成「距上一条已落盘行」的增量，并原位推进基线（只在真正落盘时调用）。
    /// <para>计数被清零（<see cref="ResetCaptureCounters"/> 类入口或宿主重建）时以当前值为增量，不得输出负值。</para>
    /// </summary>
    private static long TakeDelta(long current, ref long last)
    {
        var delta = current - last;
        if (delta < 0) delta = current;
        last = current;
        return delta;
    }

    /// <summary>
    /// 折叠账的唯一出口：**逐窗口**抑制条数由 <see cref="WindowEvidenceEmitter.FlushFold"/> 按 (窗口, source) 报出；
    /// 进程级显示层丢弃（<see cref="LogCollapser"/>）另归因到 <c>global</c>。
    /// <para>R1：旧实现把「进程级取走并清零」的 <c>LogCollapser</c> 计数记到某一个窗口名下，
    /// 两窗并存时先到者把另一窗的丢弃也吞掉。现在两类事实各有归属，互不冒领。</para>
    /// </summary>
    private void EmitCollapseAccount()
    {
        _evidence.FlushFold();

        // 进程级显示层丢弃：LogCollapser 是进程单例，只能按「全局」归因（不得记到某一个窗口名下）。
        var now = Environment.TickCount64;
        if (now - _lastCollapseAccountMs < SurfaceLogEmission.BeatMs) return;

        var dropped = LogCollapser.ConsumeSuppressed();
        var windowMs = (int)Math.Min(int.MaxValue, now - _lastCollapseAccountMs);
        _lastCollapseAccountMs = now;
        if (dropped <= 0) return;

        SurfaceLogEmission.ReportFolded("global", CollapseAccountSource, dropped);
    }

    /// <summary>
    /// 相位账出口（msgId <c>frame.pipeline.phases</c>）：九相位「跑了 / 没跑 + 为什么」的**唯一**低频出口。
    /// <para>为什么必须有这条出口：<c>FrameReport.Phases</c> / <c>PhaseOverruns</c> 全仓零读者，
    /// 且「本拍没进入九相位」的那条出口连 <c>FrameReport</c> 都不产生——相位耗时与超支事实因此永远读不到。</para>
    /// <para>不新增报告对象：泵结账时直接投影其相位行；未结账时由中止登记按**同一行类型**补齐九行
    /// <see cref="FramePhaseStatus.NotRun"/>。两种来源共用本行与同一 schema。</para>
    /// </summary>
    private void EmitPhaseAccount(FrameIdentity identity)
    {
        var (source, _, abort, withinBudget, rows) = _renderer.ReadPhaseAccount();
        if (rows.Count == 0) return;
        // 本拍**真的没有结账**（未进入合成 / 输入等价跳过 / 纯 CPU）：不落行。
        // 「无相位账」由缺行本身表达；补九行 NotRun 只是把同一结论逐字重述（且会掩盖真正的结论变化）。
        if (string.Equals(source, SurfaceFramePhaseAccount.SourceNone, StringComparison.Ordinal)) return;

        // 九行压成一条：相位=状态:明细（状态小写；ran 的明细是毫秒，其余是受控原因）。
        var phases = string.Join(",", rows.Select(row =>
            row.Phase + "=" + row.Status.ToString().ToLowerInvariant() + ":"
            + (row.Status == FramePhaseStatus.Ran
                ? Math.Round(row.ElapsedMs, 2).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : row.DegradeReason ?? "-")));
        var overruns = rows.Count(row => row.Over);

        // 形状签名 = 来源 + 中止 + 九相位状态/原因（Ran 只记 ran，不记毫秒，也不记帧号）：
        // 相位耗时逐拍在变，把它放进签名等于每拍一行；耗时本身仍由落盘行的 phases 字段承载（模板不变）。
        // 预算判定是测量结果（随负载真假交替），不是结构身份：进签名会让 30s 心跳永不生效。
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

    /// <summary>
    /// 采集封送耗时证据行（msgId <c>frame.pipeline.capture.wait</c>）：窗口最多一条，只记**本拍成功封送**事实。
    /// <para>本行只承载「纯排队 + 执行」两个可分离量。放弃拍没有这两个量（上界覆盖排队与执行且被截断），
    /// 其全部事实由采集点 <c>surface.capture.marshal_timeout.queue</c> 逐拍发出（同拍互斥，不另发同义行）。</para>
    /// </summary>
    private void EmitCaptureWaitEvidence(FrameIdentity identity)
    {
        // 只有成功封送才有「纯排队 + 执行」两段可分离量；放弃/未封送 ⇒ 无本行（见方法注释）。
        var sample = _tickMarshal;
        if (sample.Abandoned || sample.QueueMs is null || sample.ExecMs is null) return;
        var queueMs = sample.QueueMs.Value;
        var execMs = sample.ExecMs.Value;

        _evidence.Emit(_captureWaitEvidence, _ => new
        {
            window = _windowId,
            frame = Measurement(identity.Frame),
            captureWaitMs = Math.Round(queueMs, 2),
            // 帧账不变量（G4/B-1）：本拍无帧 ⇒ 封送累计数不得冒充本拍事实
            //（历史缺陷：frame=absent 与 captureMarshals=8 并存）。
            captureMarshals = identity.Frame is null ? UnknownTokens.Dash : (object)CaptureMarshalCount,
            captureExecMs = Math.Round(execMs, 2),
        });
    }

    /// <summary>
    /// 「合成是否已离开 UI 线程」的证据行（msgId <c>frame.pipeline.compose.thread</c>）：窗口最多一条。
    /// <para>取 <see cref="SurfaceFrameRefreshRenderer.LastComposeThreadId"/>—— 它在 Compose 工作体内部取，
    /// 因此 <c>composeThreadId == uiThreadId</c> 即「合成事实仍在 UI 线程」（组合根未装配/车道 inline 的直接判据）。</para>
    /// <para>本行只保留线程身份：同一帧的合成耗时已由 <c>frame.pipeline.timing</c> 的 composeMs 承载，
    /// 两处写同一个值（逐字相同）只会制造「两个独立测量」的错觉。</para>
    /// </summary>
    /// <param name="rendered">本拍是否真的走过渲染（服务层可在渲染前早退）。</param>
    private void EmitComposeThreadEvidence(FrameIdentity identity, bool rendered)
    {
        // 「本拍合成过」只有**一个**判据：LastComposeThreadId 逐拍复位，>0 即本拍确有成功合成。
        // 不再叠加 LastComposeMs 的第二道闸：合成耗时是计时刻度的事实，关掉计时也会让本行消失
        // （线程身份根本不是耗时测量，不该被计时开关连带）。
        var lastThreadId = _renderer.LastComposeThreadId;
        if (!rendered || lastThreadId <= 0) return;

        var window = identity.Window;
        var frame = Measurement(identity.Frame);
        var uiThreadId = _uiThreadId;
        var composeThreadId = lastThreadId;

        _evidence.EmitShape(_composeThreadEvidence, uiThreadId + "|" + composeThreadId, _ => new
        {
            window,
            frame,
            uiThreadId,
            composeThreadId,
        });
    }

    /// <summary>
    /// 脏源（宿主本地：pointer/light/layout/full）+ 本拍车道（**契约字段 <see cref="RefreshCycleResult.Trigger"/>**）
    /// + 指针命中集（#skip / #hits=n / #full）+ 结论受控码；压进一个占位符，避免为诊断再加字段。
    /// <para>车道不再读环境值 <c>RefreshCycleContext.Trigger</c>：那会把「调度器这次怎么调的」与「本拍结论」
    /// 分成两个真相源；<paramref name="trigger"/> 来自本拍返回值，与 <c>frame.pipeline.health.trigger</c> 同源。</para>
    /// <para>结论码覆盖全部 6 个 <see cref="RefreshOutcome"/>（changed/unchanged/skipped/failed/blocked/canceled），
    /// 不再只把 <c>Failed</c> 加个后缀、其余同形。</para>
    /// </summary>
    private string DescribeTrigger(RefreshTrigger trigger, RefreshOutcome outcome)
    {
        // 脏源标签只来自宿主本地（**不经调度器 scope**）：写侧 6 个 scope 与取数侧 need.Scope 交集为 0，
        // 继续把它们当过滤键只会制造「永不命中的过滤」。这里只回答「谁踢的这一拍」。
        var source = System.Threading.Volatile.Read(ref _dirtyReason) ?? "full";

        if (string.Equals(source, "pointer", StringComparison.Ordinal))
        {
            var hits = System.Threading.Volatile.Read(ref _lastPointerHitCards);
            var dirty = System.Threading.Volatile.Read(ref _lastPointerDirtyCards);
            source = hits == PointerGeometryUnknown
                ? source + "#full"
                : hits == 0
                    ? source + "#skip"
                    : source + "#hits=" + hits + "#dirty=" + dirty;
        }

        return source + "@" + trigger + "/" + OutcomeCode(outcome);
    }

    /// <summary>
    /// 脏源**结构标签**（不含 <c>#hits=/#dirty=</c> 计数）：只供日志闸的形状签名使用。
    /// <para>计数是测量值、逐拍变化；进签名等于每拍必发。落盘仍用 <see cref="DescribeTrigger"/>
    /// 的完整串（诊断需要计数），两者共享同一脏源读取点，不产生第二本账。</para>
    /// </summary>
    private string DescribeTriggerKind(RefreshTrigger trigger)
    {
        var source = System.Threading.Volatile.Read(ref _dirtyReason) ?? "full";
        // pointer-state 与 pointer 是同一个脏源**类别**（都是指针驱动），差别只是指针相位是否变化。
        // 相位逐帧抖动时若把两者当两个类别，签名每帧都在跳 ⇒ 变化分支恒成立、闸退化为直通；
        // 落盘仍用 DescribeTrigger 的完整串，`pointer-state` 诊断不丢。
        if (string.Equals(source, "pointer", StringComparison.Ordinal)
            || string.Equals(source, "pointer-state", StringComparison.Ordinal))
        {
            var hits = System.Threading.Volatile.Read(ref _lastPointerHitCards);
            source = hits == PointerGeometryUnknown ? "pointer#full" : hits == 0 ? "pointer#skip" : "pointer#hit";
        }

        return source + "@" + trigger;
    }

    private void Detach()
    {
        var report = _carrier.Detach(ApplyDetachEffects);
        // 未装配也要收口：构造期订阅的几何事件不由装配闸管，必须与收口副作用对称清零。
        if (report.Outcome == CarrierDetachOutcome.NotAttached) ApplyDetachEffects();
        // 收口后清空**本窗口**的尾随占位：句柄销毁后未执行的尾随动作不会再回来。
        // 不再调用进程级 UiPost.ResetTail()——那会释放其他存活窗口的键占位，跨窗口互相干扰。
        _projectionTail.Clear();
        // 窗口结束即摘除宿主注册：此后 LookupSnapshot/ScopeOf/StateOf 不再返回已收口宿主。
        Hosts.Remove(_form);
    }

    /// <summary>收口副作用（与装配副作用对称；重复执行幂等）。</summary>
    private void ApplyDetachEffects()
    {
        SurfacePresentHost.Detach(_form);
        _lightSource.Stop();
        _layoutSource.Stop();
        _form.SizeChanged -= OnWindowGeometryChanged;
        _form.LocationChanged -= OnWindowGeometryChanged;
        _form.DpiChanged -= OnWindowGeometryChanged;
        _form.DpiChangedAfterParent -= OnWindowGeometryChanged;
        // 窗口结束即注销该窗口作用域：同 id 的下一个宿主重新注册，禁留旧代视口。
        WindowSurfaceScopeRegistry.Unregister(_windowId);
        WinFormsPointerSource.Instance.Changed -= OnPointerChanged;
        SurfaceLightRegistry.PublishPointer(null);
        _service?.Detach();
        _pendingService = null;
        // 先摘掉本拍快照钉再释放帧：否则 LookupSnapshot 仍会返回 _paintSnapshot（已 ReleaseFrames 的帧），
        // 窗口关闭后的绘制/探针读位图即 use-after-dispose。
        _paintSnapshot = null;
        _store.Clear();
        if (PendingEnsureCount == 0) UnhookIdle();

        // 窗口结束：代际记账随窗口清除（ForgetKey 只清记账、不取消在飞项；关闭后不得再用同 key 入队新代际）。
        _generationGate.Reset(_windowId);
        RefreshLane?.ForgetKey(_slotKey);
        ComposeLane?.ForgetKey(_windowId);
        // 相位中止登记按窗口键分槽，生命周期 = 窗口生命周期：窗口结束即丢弃该键，不留跨窗残留。
        SurfaceFramePhaseAccount.Forget(_slotKey);
        // 阶段样本账同样按窗口生命周期回收（Drain 只在发射点发生，窗口中途销毁时须显式丢弃）。
        SurfaceFrameStageAccount.Forget(_windowId);

        _service = null;

        // 帧推进调度随窗口生命周期结束：取消延迟回调，避免销毁后继续投递 MarkDirty。
        try
        {
            _life.Cancel();
        }
        catch (System.ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 本拍采集（UI 线程封送）：返回**一次尝试的完整结果**（输入，或一个显式缺席原因）。
    /// <para>缺席原因的判定实现只有两处：窗体条件见 <see cref="SkinDecorator.WindowAbsenceOf"/>（WindowDisposed 的唯一产出实现），
    /// 视口/空集见 <see cref="SkinDecorator.CaptureAttempt"/>；本方法只转发，不另写一份判断。</para>
    /// <para>「沿用上一拍输入」是**产出的一种来源**（<see cref="SurfaceCaptureAttempt.IsReused"/>），与缺席正交：
    /// 沿用拍照样走结算（解除阻塞、归零连续段）并产出背板事实，只是不推进采集/封送计数。</para>
    /// </summary>
    private SurfaceCaptureAttempt CaptureInput()
    {
        if (SkinDecorator.WindowAbsenceOf(_form) is { } windowAbsence)
        {
            return SurfaceCaptureAttempt.Missing(windowAbsence);
        }

        // 本次采集通道开始：清空卡片级派生投影（唯一入口）。零封送复用 ⇒ 投影为空 = 「本帧无卡片变化」；
        // 真正采集 ⇒ Store/Forget 在封送体内把变更键填回。投影与「是否需要采集」无关，后者只看 CanSkip/DirtyCount。
        _cards.BeginPass();

        if (ForceFullCapture) _cards.MarkFull();

        // 零封送快路径：无脏控件 + 无全量失效 + 账本里已有可用输入 ⇒ 沿用上一拍卡片。
        // 指针是逐帧独立真值（Pointer 事件本就在 UI 线程），只换 Pointer，不重算任何几何。
        // 这不改变「一帧」的语义：指纹只随卡片/背景/视口变化，指针变化仍会推动光斑重绘。
        // 背板**不沿用输入里的旧引用**：源是背板事实的唯一 producer，这里投影它此刻的事实
        // （沿用拍不驱动采集，但仍交付可消费的背板事实；见 SurfaceWindowBackdropSource.Current）。
        if (_cards.CanSkip && _renderer.LastUsableInput is { } reusable)
        {
            System.Threading.Interlocked.Increment(ref _captureSkips);
            var reused = reusable with
            {
                Pointer = ReadPointerSample(),
                Backdrop = SurfaceWindowBackdropSource.Current(_form),
            };
            // 复用帧的卡数同样是本拍事实（复用不是「没有采集」，健康行不得读成 0）。
            _tickCapturedCards = reused.Cards.Count;
            var settledReuse = SettleCapture(CaptureSettleFact.Reused(reused));

            // 沿用拍的证据行：按「背板可用性/版本」做变化必发 + 1s 兜底（持续沿用不逐拍刷屏，
            // 但 backdropAgeMs 每秒可读——「背板在复用拍是否无界变旧」因此可判；
            // 此前快路径直接返回，这两条证据整条缺失，「输入等价跳过」与「没有输入」在日志上同形）。
            var backdrop = reused.Backdrop;
            var backdropState = backdrop is { Available: true } ? "sampled" : "emulated";
            var backdropVersion = backdrop is null
                ? UnknownTokens.Dash
                : backdrop.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (SurfaceLogEmission.ShouldEmitChanged(
                    CaptureMarshalTimingMsgId,
                    _windowId,
                    "reused|" + backdropState + "|" + backdropVersion,
                    SurfaceLogEmission.CaptureWaitMs))
            {
                // 沿用拍没有排队/执行/往返三段（本拍根本没发起封送）⇒ null，绑定期产出缺值令牌，不以 0 冒充。
                EmitCaptureEvidence("reused", marshaled: false, dirty: 0, computed: 0, reused,
                    queueMs: null, execMs: null, roundTripMs: null);
            }

            return settledReuse;
        }

        var dirty = _cards.DirtyCount;
        var full = _cards.IsFull;
        var attempt = SurfaceCaptureAttempt.None;
        var queueMs = 0.0;
        var execMs = 0.0;

        // 纯封送等待 = 从发起 Invoke 到 UI 线程真正开始执行采集的时长（不含采集自身耗时）。
        // 旧 waitMs 是 TickCount64 的整段往返（等待 + 采集执行，且粒度约 15.6ms），无法拆出「等待」。
        var marshaled = _form.InvokeRequired;
        var blockedStartedTick = Environment.TickCount64;

        void Capture() => attempt = SkinDecorator.CaptureAttempt(_form, _cards);

        if (marshaled)
        {
            // E-13：同步封送必须有界。UI 线程被长任务占住时，无超时 Invoke 会让刷新线程永久等待，
            // 且在飞的 _ticking 一直为 1（后续 Kick 全被挡）。超时 = 本拍无输入 + 计数 + 日志，下一拍重试。
            // 协议（投递 → 有界等待 → 超时放弃 → 迟到结果丢弃 → 完成续延回收）的唯一实现在
            // Strategy.SurfaceHosting.BoundMarshalProtocol；本类只给载体能力（BeginInvoke/EndInvoke）。
            // 放弃回调只**搬运事实**（协议给的原因码），不在这里写计数/健康面——那是 SettleCapture 的唯一职责。
            string? abandonedReason = null;
            var marshal = BoundMarshalProtocol.Run(
                action => _form.BeginInvoke(action),
                handle => _form.EndInvoke(handle),
                Capture,
                CaptureMarshalBound,
                reason => abandonedReason = reason);

            // 阻塞墙钟两路同义（自投递起到本方法返回），与计数/健康面一起由 SettleCapture 唯一入账。
            // 放弃 / 成功在这里分叉，但两者都只交事实给唯一结算点（不各自写计数、健康面、连续段、日志）。
            if (marshal.Kind == MarshalOutcomeKind.Abandoned)
            {
                return SettleCapture(CaptureSettleFact.AbandonedBy(
                    abandonedReason!,
                    marshal.WorkStarted,
                    Environment.TickCount64 - blockedStartedTick,
                    dirty,
                    full));
            }
            queueMs = marshal.WaitMs;
            execMs = marshal.ExecMs;
        }
        else
        {
            Capture();
        }
        // 整段往返（排队 + 执行 + 投递开销）：只作对照，**不是**「等待」。等待与执行分开上报，见下方 payload。
        var roundTripMs = Environment.TickCount64 - blockedStartedTick;

        var computed = _cards.LastComputed;
        var captured = attempt.Input;
        // 采集侧卡数：**本拍唯一写入点**（健康行的 capturedCards 与采集行的 cards 都读它，不各自重算）。
        _tickCapturedCards = captured?.Cards.Count;
        System.Threading.Interlocked.Increment(ref _captureCount);
        System.Threading.Interlocked.Add(ref _captureDirtyControls, dirty);
        System.Threading.Interlocked.Add(ref _captureComputedControls, computed);

        // 结算（**唯一判定点 + 唯一写点**）：清阻塞 / 归零连续段 / 归零失活上报 / 封送分母 / 成功封送数 /
        // 计时样本 / 阻塞入账，全部由这一处写，本方法不再各自落笔。
        var settled = SettleCapture(CaptureSettleFact.Completed(attempt, marshaled, queueMs, execMs, roundTripMs));

        // 采集执行拍的证据行：未封送的直采两段为 0（真实的「没有等待」），往返照实测上报。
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

    /// <summary>
    /// 采集/沿用的证据行（封送分账 + 背板来源，同一拍成对出现）。
    /// <para>为什么提取成一处：采集执行拍与沿用拍此前各走一半——沿用拍在快路径直接返回，两条证据都没走到；
    /// 现在两条路径共用同一发射实现，差异只由 <paramref name="kind"/> 与时间字段的「有值 / 无值」表达。</para>
    /// </summary>
    /// <param name="kind">full（全量）/ delta（增量）/ reused（沿用上一拍，未发起采集）。</param>
    /// <param name="marshaled">本拍是否跨线程封送（沿用拍恒 false）。</param>
    /// <param name="dirty">本拍脏控件数（真实值；沿用拍为 0，不是占位）。</param>
    /// <param name="computed">本拍真正做 Win32 换算的控件数（真实值；沿用拍为 0）。</param>
    /// <param name="input">本拍输入（采集产出或沿用；决定背板证据面的取值）。</param>
    /// <param name="queueMs">纯排队；沿用拍 null（该段不存在），绑定期产出缺值令牌。</param>
    /// <param name="execMs">采集体自身耗时；沿用拍 null（同上）。</param>
    /// <param name="roundTripMs">整段往返；沿用拍 null（同上）。</param>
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
        // 本窗口呈现账一次读齐（不逐字段读静态量：那会把别的窗口算进来，也会读到不同拍的组合）。
        var present = SurfacePresentHost.FactsOf(_form);

        // 语义边界：surface.capture.marshal.timing 只讲「采集与封送」（窗口/方式/增量规模/排队-执行-往返三段时间）；
        // 背板来源与陈旧度是另一条语义（背面层），由紧随其后的 surface.backdrop.sample 承载。
        _evidence.Emit(_captureMarshalEvidence, _ => new
        {
            window = _windowId,
            kind,
            marshaled,
            dirty,
            computed,
            // 采集侧卡数：与健康行同源（_tickCapturedCards）；无采集 ⇒ 占位词，不冒充「0 张卡」。
            cards = Measurement(_tickCapturedCards),
            // 量纲分账（同一行三个数不得互相替代）：
            //   queueMs     = 纯排队（投递 → UI 线程开始执行），未封送 ⇒ 0；
            //   execMs      = 采集体自身耗时，未封送 ⇒ 0（计时口径与 queueMs 不同源，禁止相减得到对方）；
            //   roundTripMs = 整段往返，含投递开销与 TickCount64 的 ~15.6ms 粒度，只作对照。
            // 键名为什么不是 waitMs：旧键 waitMs 在历史行里是「整段往返」量纲，同名同键会让新旧行静默不可比。
            // 沿用拍传 null ⇒ 缺值令牌（这三段根本没发生），不落成 0。
            queueMs = Milliseconds(queueMs),
            execMs = Milliseconds(execMs),
            roundTripMs = Milliseconds(roundTripMs),
            // 单帧单代（判据 C）：本 Paint 周期绑定的快照代次数；>1 即同屏混代。
            paintedGenerations = PaintedGenerationCount,
            mixedGenerationFrames = MixedGenerationFrameCount,
            // 顺序证据（判据 A）：声明序条目 / 声明表外条目（后者必须为 0）；无账本 ⇒ absent（不是 0）。
            orderedDraws = SurfacePresentHost.PresentCounterText.Of(present, x => x.OrderedDraws),
            unorderedDraws = SurfacePresentHost.PresentCounterText.Of(present, x => x.UnorderedDraws),
            // legacy 口径：相交卡的实际落笔序是否偏离声明序（当前会红；不相交的卡不作判断）。
            orderMismatchFrames = OrderMismatchFrameCount,
            // 载体 z 序是否构成第二套叠放真源：落笔盒两两相交对数（未作判断 ⇒ 占位词，不是 -1/0）。
            paintedOverlapPairs = _lastPaintedOverlapPairs is { } overlapPairs ? (object)overlapPairs : UnknownTokens.Dash,
            // 上屏链路证据（接管判据）：控件拷贝数，以及整屏求值执行数、产出 tile 数、失败数。
            // （presentRequests/composedPresents 与四条空交付出口已移到每拍健康行 frame.pipeline.health：
            //   本行只在「采集成功」路径上执行，失败拍永远看不到它们。合成次数也不再单列第二本账：
            //   它就是 health.composedPresents。）
            cardBlits = SurfacePresentHost.PresentCounterText.Of(present, x => x.CardBlits),
            captureSkips = SurfacePresentHost.PresentCounterText.Of(present, x => x.CaptureSkips),
            evalRuns = SurfacePresentHost.PresentCounterText.Of(present, x => x.EvalRuns),
            evalTiles = SurfacePresentHost.PresentCounterText.Of(present, x => x.EvalTiles),
            evalFailures = SurfacePresentHost.PresentCounterText.Of(present, x => x.EvalFailures),
        });

        // 背板证据（判据 D）：是否**真采样**、来源、版本、年龄。近似路径在这里与其他 Info 同频，
        // 不再依赖 Debug + 节流的 `SkinDecorator_skipped`（01 §3：那条被埋掉后「看起来 0」）。
        _evidence.Emit(_backdropEvidence, _ => new
        {
            window = _windowId,
            backdropSampled = input?.Backdrop is { Available: true },
            backdropEmulated = input?.Backdrop is not { Available: true },
            // 无背板事实 ⇒ 占位词（不把「没有版本」写成 0）。
            backdropVersion = input?.Backdrop is { } backdrop ? (object)backdrop.Version : UnknownTokens.Dash,
            backdropSource = input?.Backdrop?.Detail is { Length: > 0 } detail ? detail : UnknownTokens.Dash,
            backdropAgeMs = SurfaceWindowBackdropSource.LastAgeMs(_form),
        });
    }

    /// <summary>本拍采集结算的三种结论（封闭，不扩展成第四态）。</summary>
    private enum CaptureSettlement
    {
        /// <summary>本拍拿到了执行权并走完了采集（结果可能是输入，也可能是显式缺席）。</summary>
        Completed = 0,

        /// <summary>本拍没有发起采集，沿用账本里上一拍可用输入（**不是缺席**）。</summary>
        Reused,

        /// <summary>封送在途超过上界，本拍放弃（迟到结果被协议丢弃）。</summary>
        Abandoned,
    }

    /// <summary>
    /// 本拍采集的**结算事实**（调用方只交事实，不交口径）：
    /// 为什么（<see cref="AbandonedReason"/>）、等了多久（<see cref="BlockedMs"/>）、上界内跑没跑
    /// （<see cref="WorkStarted"/>）、本拍脏/全量规模（<see cref="Dirty"/>/<see cref="Full"/>）。
    /// </summary>
    private readonly record struct CaptureSettleFact(
        CaptureSettlement Settlement,
        SurfaceCaptureAttempt Attempt,
        string? AbandonedReason,
        bool WorkStarted,
        bool Marshaled,
        double QueueMs,
        double ExecMs,
        double BlockedMs,
        int Dirty,
        bool Full)
    {
        /// <summary>完成拍：本拍走完了采集（计时/规模由封送协议给出）。</summary>
        internal static CaptureSettleFact Completed(
            SurfaceCaptureAttempt attempt, bool marshaled, double queueMs, double execMs, double blockedMs)
            => new(CaptureSettlement.Completed, attempt, null, false, marshaled, queueMs, execMs, blockedMs, 0, false);

        /// <summary>沿用拍：本拍没有发起采集，用账本里上一拍可用输入（不是缺席，也不是新采集）。</summary>
        internal static CaptureSettleFact Reused(SurfaceFrameInput input)
            => new(CaptureSettlement.Reused, SurfaceCaptureAttempt.Reused(input), null, false, false, 0, 0, 0, 0, false);

        /// <summary>放弃拍：原因码来自封送协议（不在调用点另造字符串）。</summary>
        internal static CaptureSettleFact AbandonedBy(
            string reason, bool workStarted, double blockedMs, int dirty, bool full)
            => new(CaptureSettlement.Abandoned, SurfaceCaptureAttempt.None, reason, workStarted, true, 0, 0, blockedMs, dirty, full);
    }

    /// <summary>
    /// 本拍采集的**唯一判定点与唯一写点**（改前：超时计数 / 封送分母 / 计时样本 / 健康面 / 连续段由多个字段各自写）。
    /// <para>调用方只交事实；「算不算放弃、记哪几个数、健康面怎么反映」全部在这里决定，不接收布尔口径参数。</para>
    /// <para>阻塞墙钟两路同义（自投递起到本方法返回），在这里一次入账；放弃态的排队/执行仍为不可用（null），不以 0 冒充。</para>
    /// </summary>
    private SurfaceCaptureAttempt SettleCapture(CaptureSettleFact fact)
    {
        if (fact.Marshaled) System.Threading.Interlocked.Increment(ref _captureMarshalAttempts);
        if (fact.BlockedMs > 0) _renderer.ReportCaptureBlocked(fact.BlockedMs);

        if (fact.Settlement == CaptureSettlement.Completed)
        {
            if (fact.Marshaled) System.Threading.Interlocked.Increment(ref _captureMarshals);
            _tickMarshal = fact.Marshaled
                ? new CaptureMarshalSample(Abandoned: false, QueueMs: fact.QueueMs, ExecMs: fact.ExecMs)
                : CaptureMarshalSample.NotMarshaled;
            // 成功走完封送 ⇒ 解除上拍的超时阻塞（Blocked 只表达「最近一次失败原因」）。
            SurfaceFrameHealth.ClearBlocked();
            // 连续段结束：下一次失活判定必须重新累计 N 拍（不允许跨段沿用旧计数）。
            _captureTimeoutStreak = 0;
            System.Threading.Interlocked.Exchange(ref _frameSourceInactiveReported, 0);
            return fact.Attempt;
        }

        if (fact.Settlement == CaptureSettlement.Reused)
        {
            // 沿用不是采集：不推进采集/封送分母（CaptureCount 的口径是「真的执行了采集体」）。
            // 但它证明输入可用 ⇒ 与成功采集同等地解除阻塞、归零连续段——此前快路径直接返回，
            // 一次成功沿用永远清不掉上一次超时留下的 Blocked（健康面一直停在旧失败原因）。
            _tickMarshal = CaptureMarshalSample.NotMarshaled;
            SurfaceFrameHealth.ClearBlocked();
            _captureTimeoutStreak = 0;
            System.Threading.Interlocked.Exchange(ref _frameSourceInactiveReported, 0);
            return fact.Attempt;
        }

        // 放弃拍：迟到结果已丢弃，本拍没有可分离的排队/执行量（上界覆盖两段且被截断）。
        System.Threading.Interlocked.Increment(ref _captureTimeouts);
        _tickMarshal = new CaptureMarshalSample(Abandoned: true, QueueMs: null, ExecMs: null);
        // 状态机必须反映「本拍为什么没有输入」：只记计数不置 Blocked，健康读数会是 lastBlockedReason=null。
        SurfaceFrameHealth.RecordBlocked(fact.AbandonedReason!);

        // 唯一出口：本行即超时拍的全部事实（timeoutMs/dirty/full/streak 同源），
        // 帧管线侧不再另发一条 abandoned（同一拍同一事实，两个 msgId 会被按 msgId 计数成 2 倍）。
        var streak = ++_captureTimeoutStreak;
        _evidence.Emit(_captureTimeoutEvidence, _ => new
        {
            window = _windowId,
            // 放弃态没有纯排队量：封送协议给的是「自投递起到放弃时刻」的截断总量（≥上界、含未知执行份额），
            // 放进本键就是同名不同义。这里给「未知」（null），令牌由 LogAbsent 在绑定期产出；
            // 真实总量待词表增字段后另出一列。
            queueMs = (object?)null,
            timeoutMs = CaptureMarshalTimeoutMs,
            dirty = fact.Dirty,
            full = fact.Full,
            blocked = fact.AbandonedReason,
            // 上界覆盖「排队 + 执行」两段，这里给出唯一可测的分界事实：
            // false ⇒ 放弃瞬间委托尚未开始执行（本拍采集体没开跑）；true ⇒ 已开跑但未跑完。
            workStarted = fact.WorkStarted,
            streak,
        });

        // B5：单拍有界不等于整体有界。连续 N 拍都取不到输入 ⇒ 帧源判定失活并发裁决，
        // 否则「每拍安静地失败一次」永远不会升级为可入账的结论（70s 不产帧场景）。
        if (streak >= CaptureTimeoutStreakLimit
            && System.Threading.Interlocked.Exchange(ref _frameSourceInactiveReported, 1) == 0)
        {
            JudgmentHub.Publish(JudgmentFact.Fail(
                "frame", "capture", "frame-source-inactive",
                $"连续 {streak} 拍采集封送超时（timeoutMs={CaptureMarshalTimeoutMs}）：帧源判定失活",
                JudgmentCounts.Of(("streak", streak), ("timeouts", (int)CaptureTimeoutCount))));
            _evidence.Emit(_sourceInactiveEvidence, _ => new
            {
                window = _windowId,
                streak,
                timeoutMs = CaptureMarshalTimeoutMs,
                timeouts = CaptureTimeoutCount,
            });
        }

        return SurfaceCaptureAttempt.Missing(SurfaceCaptureAbsence.MarshalTimeout);
    }

    private void Deliver(SurfaceFrameSnapshot snapshot)
    {
        // T2·交付代际门：只接受单调递增代际（Invoke 型消息可能乱序/重复）。
        // 被拒帧即本帧唯一所有者 ⇒ 在此释放自有位图（借用帧由帧泵 LRU 管理，ReleaseFrames 不碰）。
        if (!_generationGate.TryAccept(_windowId, snapshot.Generation))
        {
            System.Threading.Interlocked.Increment(ref _deliverySuperseded);
            snapshot.ReleaseFrames();
            return;
        }

        var timing = SurfaceFrameTiming.Enabled;
        var deliverStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
        try
        {
            // 快照里的指针是帧级真值的兜底：首帧（事件尚未到达）用它把成员补进 registry，避免死字段。
            if (!_pointerSeeded && snapshot.Pointer.Inside && SurfaceLightRegistry.Pointer is null)
            {
                _pointerSeeded = true;
                var pointer = snapshot.Pointer;
                if (_form.InvokeRequired)
                {
                    UiPost.Post(_form, () => PublishPointer(pointer), "pointer-seed");
                }
                else
                {
                    PublishPointer(pointer);
                }
            }

            _store.Publish(snapshot);
            if (_form.IsDisposed || !_form.IsHandleCreated) return;

            // 换钉 + 上一 Paint 周期收口：本拍起所有消费方只读这一代（单帧单代的唯一写入点）。
            ClosePaintCycle(snapshot);

            // 帧推进：本拍仍有缺面/未结算回读/未兑现 ⇒ 由唯一协议决定是否再推一拍（有界）。
            // 放在交付判重之前，确保被判重折叠的失败帧也能触发推进。
            AdvanceFrame(snapshot);

            // R1：交付分支只看**生效**呈现模型（像素所有权），不看「申请」——
            // 申请 composed 但尚未兑现时控件仍在自绘，按申请分支会把失效责任交给还没接管的合成段。
            var composedModel = System.Threading.Volatile.Read(ref _presentModel) == (int)SurfacePresentModel.Composed;

            // 判重键单源（_deliveredFingerprint）：模型迁移时在 ObservePresentCore 里清空，
            // 因此同一指纹在 legacy 交付过后，迁移首帧仍会重新走 composed 上屏（不再维护第二枚指纹）。
            if (composedModel)
            {
                if (string.Equals(snapshot.Fingerprint, _deliveredFingerprint, StringComparison.Ordinal))
                {
                    System.Threading.Interlocked.Increment(ref _deliveryFingerprintSame);
                    return;
                }

                // 整窗合成申请：主驱动 = 交付（不再依赖窗体 WM_PAINT —— 客户区被 Dock=Fill 根容器
                // 整块覆盖，窗体更新区恒为空，挂在 Paint 上等于永不执行）。
                // 上屏段自己负责：合成 → 求值 → 窗体露出区 + 已挂控件（各自拷合成图对应区域）。
                var form = _form;
                var posted = UiPost.Post(form, () =>
                {
                    if (form.IsDisposed || !form.IsHandleCreated) return;
                    SurfacePresentHost.RequestPresent(form);
                }, "present-request");
                // 投递被拒 ⇒ 指纹不推进，下一拍重试（否则该帧既未上屏也不再交付）。
                if (!posted.Accepted) return;
                // 只推进「已请求上屏」的键；真实上屏由 PresentTo / 控件 blit 的成功记账（paintedBlits）。
                _deliveredFingerprint = snapshot.Fingerprint;
                return;
            }

            // 结构与上一帧完全相同 ⇒ 不失效（空闲零重绘；渲染器已去重，这里是最后一道门）。
            if (string.Equals(snapshot.Fingerprint, _deliveredFingerprint, StringComparison.Ordinal))
            {
                System.Threading.Interlocked.Increment(ref _deliveryFingerprintSame);
                return;
            }

            // **失效口径唯一来源** = 卡片采集缓存的本帧变更投影（M3），不再用全量卡键 + 整窗失效（R-05/R-06）。
            // 消失的键没有新几何，按上一帧交付时记下的**落笔矩形**擦除；只有「无任何卡级增量但指纹变了」
            // （环境光/指针光斑等整窗级像素变化）与首帧/窗口几何变化才回落整窗失效。
            // 几何真源 = 卡矩形像素 ∧ 面位图尺寸（正算落笔盒），**不用** FaceBoundsDip：
            // 它不含轮廓越界，且「面尺寸反推」与 band 的取整不同源（03 §3.1 / §5-B）。
            var scale = snapshot.Viewport.Scale;
            var painted = PaintedPixels(snapshot, scale);
            var delta = _cards.Projection;
            var union = Rectangle.Empty;
            if (!delta.All)
            {
                foreach (var key in delta.Changed)
                {
                    if (painted.TryGetValue(key, out var rect)) union = Union(union, rect);
                }

                foreach (var key in delta.Removed)
                {
                    // 消失卡：没有新面可算，只能按上一次真实落笔过的盒擦（同样 ⊇ 画过的 band）。
                    if (_deliveredPaintedPx.TryGetValue(key, out var previous)) union = Union(union, previous);
                }
            }

            // 载体 z 序是否构成第二套叠放真源：仅当卡与卡真的相交时「谁压谁」才有语义。
            // 两两相交数恒为 0 ⇒ 控件 z 序不承载叠放语义，声明序（OrderedKeys）是唯一真源。
            // 「未作判断」（超上界）⇒ null，不得与「相交 0 对」同形。
            var overlapPairs = OverlapPairs(painted.Values);
            _lastPaintedOverlapPairs = overlapPairs >= 0 ? overlapPairs : null;

            _deliveredPaintedPx.Clear();
            foreach (var pair in painted) _deliveredPaintedPx[pair.Key] = pair.Value;

            var full = delta.All || union.Width <= 0 || union.Height <= 0;
            var keys = full ? snapshot.Cards.Keys.ToArray() : delta.Changed.ToArray();
            var invalidatePosted = UiPost.Post(_form, () =>
            {
                if (_form.IsDisposed) return;
                if (full)
                {
                    System.Threading.Interlocked.Increment(ref _fullDeliveries);
                    _form.Invalidate(invalidateChildren: false);
                }
                else
                {
                    System.Threading.Interlocked.Increment(ref _deltaDeliveries);
                    System.Threading.Interlocked.Add(ref _invalidatedAreaPx, (long)union.Width * union.Height);
                    _form.Invalidate(union, invalidateChildren: false);
                }

                if (keys.Length == 0) return;
                System.Threading.Interlocked.Add(ref _invalidatedCardControls, keys.Length);
                SkinDecorator.InvalidateCards(_form, keys);
            }, "deliver-invalidate");
            // 投递被拒 ⇒ 指纹不推进，下一拍重试（否则该帧既未失效也不再交付）。
            if (!invalidatePosted.Accepted) return;
            _deliveredFingerprint = snapshot.Fingerprint;
        }
        finally
        {
            if (timing) _lastDeliverMs = SurfaceFrameTiming.ElapsedMs(deliverStarted);
            if (timing) SurfaceFrameStageAccount.RecordUi(_windowId, _lastDeliverMs.Value);
        }
    }

    private static Rectangle Union(Rectangle a, Rectangle b)
        => a.Width <= 0 || a.Height <= 0 ? b : Rectangle.Union(a, b);

    /// <summary>
    /// 换钉：把 <paramref name="snapshot"/> 定为本拍唯一可读代，并收口上一个 Paint 周期。
    /// <para>周期内出现过 ≥2 个代次 ⇒ 计一次混代（判据 C：单帧单代；当前实现应为 0）。</para>
    /// </summary>
    /// <param name="snapshot">本次交付的快照。</param>
    private void ClosePaintCycle(SurfaceFrameSnapshot snapshot)
    {
        lock (_paintedGenerations)
        {
            if (_paintedGenerations.Count > 1) System.Threading.Interlocked.Increment(ref _mixedGenerationFrames);
            _paintedGenerations.Clear();

            // 判据 A（legacy 口径）：相交的卡必须按声明序落笔。不相交 ⇒ 先后不改变像素，不作判断；
            // -1（卡数超统计上界，未算）同样不作判断，不当成 0。
            if (_paintedOrder.Count > 1 && _lastPaintedOverlapPairs is > 0 && !IsDeclaredSubsequence(_paintedOrder, snapshot))
            {
                System.Threading.Interlocked.Increment(ref _orderMismatchFrames);
            }

            _paintedOrder.Clear();
        }

        _paintSnapshot = snapshot;
    }

    /// <summary>实际落笔序是否为声明序（<see cref="SurfaceFrameSnapshot.OrderedKeys"/>）的单调子序列。</summary>
    /// <param name="painted">实际落笔键序。</param>
    /// <param name="snapshot">提供声明序。</param>
    private static bool IsDeclaredSubsequence(List<string> painted, SurfaceFrameSnapshot snapshot)
    {
        var keys = snapshot.OrderedKeys;
        var rank = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        for (var i = 0; i < keys.Count; i++) rank.TryAdd(keys[i], i);

        var last = -1;
        for (var i = 0; i < painted.Count; i++)
        {
            // 声明表里没有的键：顺序无从比较，按「不是子序列」处理（不静默放行）。
            if (!rank.TryGetValue(painted[i], out var value)) return false;
            if (value < last) return false;
            last = value;
        }

        return true;
    }

    /// <summary>
    /// 本帧每张卡在**窗体客户区像素**里的实际落笔盒（判据 B 的载体）：卡矩形像素 ⊕ 面位图尺寸，再外扩 1px。
    /// <para>为什么不用 <see cref="SurfaceCardFace.FaceBoundsDip"/>：它由材质 pad 正算，**不含**轮廓越界；
    /// 而实际落笔盒同时是父画布外阴影带（<c>SurfaceShadowBand</c>）与控件贴图（<c>FitOfFace.OuterPx</c>）的外包盒，
    /// 因此「失效 ⊇ 落笔」在这一个矩形上就能闭合。取整只走 <see cref="SurfaceRasterSpace"/>，不在调用点写 Floor/Ceil。</para>
    /// </summary>
    /// <param name="snapshot">窗口帧快照（提供卡 DIP 矩形与面位图）。</param>
    /// <param name="scale">像素 / DIP。</param>
    private static Dictionary<string, Rectangle> PaintedPixels(SurfaceFrameSnapshot snapshot, float scale)
    {
        var raster = SurfaceRasterSpace.FromRatio(scale);
        var painted = new Dictionary<string, Rectangle>(snapshot.Cards.Count, StringComparer.Ordinal);
        foreach (var pair in snapshot.Cards)
        {
            if (pair.Value.Face is not { } face || face.Width <= 0 || face.Height <= 0) continue;
            var cardPx = raster.Rect(pair.Value.Bounds);
            var outer = SurfaceFaceGeometry.OuterBoundsOfFace(cardPx, face.Size);
            // 抗锯齿墨迹向声明边界外溢出不到 1px（与 InvalidationPx 外扩 1px 同一理由）。
            painted[pair.Key] = Rectangle.Inflate(outer, 1, 1);
        }

        return painted;
    }

    /// <summary>
    /// 落笔盒两两相交的对数（判据：卡不相交 ⇒ 载体 z 序不承载叠放语义）。
    /// <para>负数 = 卡数超过统计上界，**不作判断**（不把「没算」写成 0）。</para>
    /// </summary>
    /// <param name="rects">本帧落笔盒。</param>
    private static int OverlapPairs(IEnumerable<Rectangle> rects)
    {
        var list = new List<Rectangle>(rects);
        if (list.Count < 2) return 0;
        if (list.Count > MaxOverlapSample)
        {
            return -1;
        }

        var pairs = 0;
        for (var i = 0; i < list.Count; i++)
        {
            for (var j = i + 1; j < list.Count; j++)
            {
                var hit = Rectangle.Intersect(list[i], list[j]);
                if (hit.Width > 0 && hit.Height > 0) pairs++;
            }
        }

        return pairs;
    }

    /// <summary>落笔盒相交统计的卡数上界（超过即返回 -1，避免 O(n²) 进热路径）。</summary>
    private const int MaxOverlapSample = 64;

    /// <summary>
    /// 声明端口活引用：端口在装配期由宿主静态注入，常晚于本宿主构造。
    /// 构造期按值取 <see cref="SkinDecorator.FrameGatherSource"/> 会把当时的 null 冻结，
    /// 因此每次读取都转发到静态属性，由渲染器在首次 RenderAsync 时解析。
    /// </summary>
    private sealed class SkinDecoratorPorts : ISurfaceFrameGatherSource, ISurfaceFrameModuleSource, ISurfaceFrameSourceState
    {
        internal static readonly SkinDecoratorPorts Instance = new();

        public GatherViewSpec? View => SkinDecorator.FrameGatherSource?.View;

        public IGatherModule? Create(GatherViewSpec view, SurfaceFrameContext context)
            => SkinDecorator.FrameModuleSource?.Create(view, context);

        /// <summary>组合根是否已注入声明端口（false ⇒ 首帧期 port-unbound，不是声明缺失）。</summary>
        public bool SourcesInjected
            => SkinDecorator.FrameGatherSource is not null && SkinDecorator.FrameModuleSource is not null;
    }

    /// <summary>
    /// 证据出口的 L3 适配（L1 不引用 <c>Share.SurfacePaint</c> 的唯一代价）：把「闸类别」映射到
    /// <see cref="SurfaceLogEmission"/> 的预算族。映射只此一处，五个类别一一对应，不新增第二套闸。
    /// </summary>
    private sealed class SurfaceEvidenceSink : IEvidenceSink
    {
        internal static readonly SurfaceEvidenceSink Instance = new();

        public bool Emit(
            EvidenceDeclaration declaration,
            string subject,
            string? shape,
            Func<long, object> payload,
            Action<string, int, long> fold)
            => EmitRows(declaration, subject, shape, suppressed => Write(declaration.MessageId, payload(suppressed)), fold);

        public bool EmitConclusion(
            EvidenceDeclaration declaration,
            string subject,
            string conclusion,
            Func<long, object> payload,
            Action<string, int, long> fold)
            => SurfaceLogEmission.EmitOnConclusion(
                declaration.MessageId,
                subject,
                conclusion,
                fold,
                suppressed => Write(declaration.MessageId, payload(suppressed)));

        public bool EmitRows(
            EvidenceDeclaration declaration,
            string subject,
            string? shape,
            Action<long> emitMain,
            Action<string, int, long> fold)
        {
            return declaration.Gate switch
            {
                GateKind.EveryBeat => SurfaceLogEmission.EmitEveryBeat(declaration.MessageId, subject, fold, emitMain),
                GateKind.Windowed => SurfaceLogEmission.EmitWindowed(declaration.MessageId, subject, fold, emitMain),
                GateKind.Changed => SurfaceLogEmission.EmitOnChange(
                    declaration.MessageId, subject, shape ?? string.Empty, fold, emitMain),
                GateKind.Shape => SurfaceLogEmission.EmitOnShape(
                    declaration.MessageId, subject, shape ?? string.Empty, fold, emitMain),
                // Conditional 由调用点给结构判据后走 Write，不经本分支（到这里说明类别与入口不匹配）。
                _ => false,
            };
        }

        public void Write(string messageId, object payload) => FrontEndDrivenLog.Log(messageId, payload);

        public void ReportFolded(string window, string source, long suppressed)
            => SurfaceLogEmission.ReportFolded(window, source, suppressed);

        public long ConsumeSuppressed(string messageId, string subject)
            => SurfaceLogEmission.ConsumeSuppressed(messageId, subject);
    }
}

