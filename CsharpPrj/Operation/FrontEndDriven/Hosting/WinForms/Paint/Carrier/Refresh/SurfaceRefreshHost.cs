#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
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
using Strategy.SurfaceHosting.Present;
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
    /// <summary>UI 投递与空闲钩子的唯一实现（L2；载体范围内不再出现裸 <c>BeginInvoke</c>/<c>Application.Idle</c>）。</summary>
    private static readonly WinFormsUiPost UiPost = WinFormsUiPost.Instance;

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
        => form is not null && SurfaceHostRegistry.TryGet(form, out var host) ? host._windowScope : null;

    /// <summary>
    /// 按窗口根取本窗口的 Surface 运行态（未建宿主 ⇒ null：调用方回落到进程级端口）。
    /// <para>只读入口；写入仍只经本窗口宿主。用于页色等「无显式宿主参数」的绘制路径。</para>
    /// </summary>
    internal static SurfaceWindowState? StateOf(Form? form)
        => form is not null && SurfaceHostRegistry.TryGet(form, out var host) ? host._presentationState : null;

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
    /// 呈现模型运行时（层 3）：状态机、就绪/停滞判据与计数都在这里；宿主只提供载体端口。
    /// </summary>
    private readonly SurfacePresentModelRuntime _presentRuntime;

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

    // advance 上次**实际放行**的指纹/时刻：最小间隔内的最后一次变化会在间隔到点后补放，
    // 不能只依赖闸内部“被压变化已推进指纹”的行为，否则最终状态可能要等兜底才出现。
    private string? _lastAdvanceEmittedFingerprint;
    private long _lastAdvanceEmittedAtMs;
    private bool _hasAdvanceEmitted;

    // account 的采样基线。采样与打印分离：即使本行被 60 秒心跳抑制，也照常更新基线，
    // 因而 delta* 是“最近一个实际采样窗口”的增量，不是距上次打印的 20/60 秒增量。
    private bool _accountHasSample;
    private long _lastAccountSampleMs;
    private long _lastAccountAdvance;
    private long _lastAccountHold;
    private long _lastAccountHalt;
    private long _lastAccountComposeEntries;
    private long _lastAccountComposed;
    private long _lastAccountComposeSkips;
    private long _lastAccountPumpBeats;
    private long _lastAccountPumpCards;
    private long _lastAccountFrameDelivered;
    private long _lastAccountPresentRequests;
    private bool _accountHasEmittedGlassSlots;
    private string? _lastAccountEmittedGlassSlots;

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
        // 身份轴（K4 投影）：推进只读身份轴；内容态只进入需求轴，不得决定「要不要推进」。
        var glassAxes = snapshot.Facts?.Glass.Spec is { } glassSpec
            ? UiBackend.SurfaceGlassAxes.FromSpec(glassSpec)
            : UiBackend.SurfaceGlassAxes.None;
        var facts = new SurfaceFrameAdvanceFacts(
            DeclaresGlass: glassAxes.Advance,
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
        // 间隔由协议唯一决定（本拍有无新事实），不再读全局在途数——23 卡页面的整页节拍不再被单泳道积压拖到 1fps。
        var delayMs = _frameAdvance.NextIntervalMs;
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
        // 健康面唯一投影点：每次判定都登记（同形状只是不落日志，不是不记事实）。
        Strategy.SurfaceHosting.SurfaceFrameHealth.RecordAdvance(
            decision,
            reason,
            _frameAdvance.NextIntervalMs,
            facts?.PendingRenders ?? 0,
            facts?.ReadbackBackpressured ?? false);

            // 指纹覆盖完整推进形状；不能包含 repeatedHaltDecisions，否则同键停止的每次 polls 都会“变化”。
            var advanceFingerprint = string.Create(
                CultureInfo.InvariantCulture,
                $"{decision}|{reason}|" +
                $"{(facts is { } f ? f.MissingFaces : 0)}|{(facts is { } s ? s.MissingSignature : 0)}|" +
                $"{(facts is { } a ? a.Absence.Render() : "absent")}|{(facts is { } p ? p.PendingRenders : 0)}|" +
                $"{(facts is { } st ? st.StaleFaces : 0)}|{(facts is { } g && g.DeclaresGlass)}|" +
                $"{(facts is { } rc && rc.NeedsGlassRecovery)}|{(facts is { } sd && sd.SlotDisabled)}|" +
                $"{FrameVisibilityGate.Code(visibility)}|{(facts is { } bp && bp.ReadbackBackpressured ? "soft" : "normal")}|" +
                $"{_frameAdvance.HaltTransitions}");

            // 稳定 halt（含 target-met/no-glass/episode-cap）不做周期正文兜底；其他状态 30s 心跳。
            var fallbackWindowMs = decision == SurfaceFrameAdvanceDecision.Halt ? 0 : FrameAdvanceHeartbeatMs;
            var nowMs = Environment.TickCount64;
            var pendingFinalChange = _hasAdvanceEmitted
                                     && !string.Equals(_lastAdvanceEmittedFingerprint, advanceFingerprint, StringComparison.Ordinal)
                                     && nowMs - _lastAdvanceEmittedAtMs >= FrameAdvanceMinIntervalMs;
            var gateKey = "surface.frame.advance.v2|" + _windowId;
            if (!Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(
                    gateKey,
                    advanceFingerprint,
                    fallbackWindowMs,
                    force: pendingFinalChange,
                    minIntervalMs: FrameAdvanceMinIntervalMs,
                    out long suppressedFromGate))
            {
                return;
            }

            _hasAdvanceEmitted = true;
            _lastAdvanceEmittedFingerprint = advanceFingerprint;
            _lastAdvanceEmittedAtMs = nowMs;

            FrontEndDrivenLog.Log("surface.frame.advance.v2", new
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
                haltTransitions = _frameAdvance.HaltTransitions,
                repeatedHaltDecisions = _frameAdvance.RepeatedHaltDecisions,
                unresolvedAtHalt = _frameAdvance.UnresolvedAtHalt,
                haltMissingFaces = _frameAdvance.HaltMissingFaces,
                haltSignature = _frameAdvance.HaltSignature,
                // v2 不声明框架 dedup；当前 HandlersService 不会对无 dedup 消息追加 suppressed。
                suppressed = suppressedFromGate,
            });
    }

    /// <summary>
    /// 向窗口的唯一推进协议问一次（上屏宿主 / 心跳共用）：返回 true = 已排队一次重采。
    /// <para>未挂载 / 无快照 ⇒ false（没有可判定的帧事实）。</para>
    /// </summary>
    internal static bool RequestFrameAdvance(Form? form)
    {
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return false;
        var snapshot = LookupSnapshot(form).Snapshot;
        return host.AdvanceFrame(snapshot) == SurfaceFrameAdvanceDecision.Advance;
    }

    private const int FrameAdvanceMinIntervalMs = 1_000;
    private const int FrameAdvanceHeartbeatMs = 30_000;

    /// <summary>帧性能剖析开关（默认关闭）：timing/screen_eval 属诊断明细，需显式开启。</summary>
    internal static readonly bool FrameProfileEnabled =
        string.Equals(Environment.GetEnvironmentVariable("SURFACE_FRAME_PROFILE"), "1", StringComparison.Ordinal);

    /// <summary>account 采样/差分窗口：每 10 秒更新一次基线，与是否打印无关。</summary>
    private const int FrameAccountSampleMs = 10_000;

    /// <summary>account 无变化心跳：最快 10 秒随变化输出，稳定后 60 秒一行。</summary>
    private const int FrameAccountHeartbeatMs = 60_000;

    /// <summary>
    /// 周期帧账 v2：最快每 10 秒采样并更新 delta 基线；变化行最快 10 秒一条，无变化 60 秒心跳。
    /// <para>累计字段保留旧口径；delta* 是最近一个实际采样窗口的增量（首行=当前累计），
    /// 由 <c>deltaWindowMs</c> 给出真实经过毫秒；心跳行重复最近采样窗口的 delta，不冒充 60 秒增量。</para>
    /// </summary>
    internal static void EmitFrameAccount(Form? form, long sinceMountMs)
    {
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;
        var nowMs = Environment.TickCount64;
        if (host._accountHasSample && nowMs - host._lastAccountSampleMs < FrameAccountSampleMs) return;
        host.EmitFrameAccountCore(sinceMountMs, nowMs);
    }

    internal static long ActualWindowMs(bool hasPreviousSample, long previousSampleMs, long nowMs)
        => hasPreviousSample ? Math.Max(0, nowMs - previousSampleMs) : 0;

    private static long NonNegativeDelta(long current, long previous) => Math.Max(0, current - previous);

    /// <summary>本窗口的周期帧账落盘体；account 是否打印不影响 stage 账的既有 drain。</summary>
    private void EmitFrameAccountCore(long sinceMountMs, long nowMs)
    {
        var present = SurfacePresentHost.FactsOf(_form);
        var advance = _frameAdvance.AdvanceDecisions;
        var hold = _frameAdvance.HoldDecisions;
        var halt = _frameAdvance.HaltDecisions;
        var composeEntries = SurfaceFrameComposer.ComposeEntries;
        var composed = SurfaceFrameComposer.ComposeCalls;
        var composeSkips = SurfaceFrameComposer.ComposeSkips;
        var pumpBeats = SurfaceEngineFramePump.BeatCalls;
        var pumpCards = SurfaceEngineFramePump.CardBeats;
        var frameDelivered = Strategy.SurfaceHosting.SurfaceFrameHealth.DeliveredFrames;
        var presentRequests = present is { } p ? p.PresentRequests : 0;

        var deltaAdvance = NonNegativeDelta(advance, _lastAccountAdvance);
        var deltaHold = NonNegativeDelta(hold, _lastAccountHold);
        var deltaHalt = NonNegativeDelta(halt, _lastAccountHalt);
        var deltaComposeEntries = NonNegativeDelta(composeEntries, _lastAccountComposeEntries);
        var deltaComposed = NonNegativeDelta(composed, _lastAccountComposed);
        var deltaComposeSkips = NonNegativeDelta(composeSkips, _lastAccountComposeSkips);
        var deltaPumpBeats = NonNegativeDelta(pumpBeats, _lastAccountPumpBeats);
        var deltaPumpCards = NonNegativeDelta(pumpCards, _lastAccountPumpCards);
        var deltaFrameDelivered = NonNegativeDelta(frameDelivered, _lastAccountFrameDelivered);
        long? deltaPresentRequests = present is null
            ? (long?)null
            : NonNegativeDelta(presentRequests, _lastAccountPresentRequests);

        // 先更新采样基线，再决定是否打印：被抑制的采样不能让下一次 delta 膨胀成 20/60 秒。
        _lastAccountAdvance = advance;
        _lastAccountHold = hold;
        _lastAccountHalt = halt;
        _lastAccountComposeEntries = composeEntries;
        _lastAccountComposed = composed;
        _lastAccountComposeSkips = composeSkips;
        _lastAccountPumpBeats = pumpBeats;
        _lastAccountPumpCards = pumpCards;
        _lastAccountFrameDelivered = frameDelivered;
        if (present is not null) _lastAccountPresentRequests = presentRequests;
        var deltaWindowMs = ActualWindowMs(_accountHasSample, _lastAccountSampleMs, nowMs);
        _accountHasSample = true;
        _lastAccountSampleMs = nowMs;

        // 本窗口的代次关联账（合成器出口 + 上屏出口两条写点；读取不参与像素决策）。
        var generations = SurfaceFrameGenerationLedger.FactsOf(_windowId);
        var freshDelivered = Strategy.SurfaceHosting.SurfaceFrameHealth.FreshDeliveredFrames;
        var glassSlots = SurfaceFrameComposer.LastGlassSlots;
        var glassSlotsChanged = !_accountHasEmittedGlassSlots
                                || !string.Equals(_lastAccountEmittedGlassSlots, glassSlots, StringComparison.Ordinal);
        // 累计 advance/hold/halt 与 repeatedHaltDecisions 会随重复询问增长，不能进入“是否新事实”指纹；
        // 否则稳定 halt 仍每 10 秒被当成变化。deltaHalt 同理只作正文计数，不触发额外摘要。
        var fingerprint = string.Create(
            CultureInfo.InvariantCulture,
            $"{deltaAdvance}|{deltaHold}|{_frameAdvance.HaltTransitions}|" +
            $"{_frameAdvance.UnresolvedAtHalt}|{_frameAdvance.HaltMissingFaces}|{_frameAdvance.HaltSignature}|" +
            $"{composeEntries}|{composed}|{composeSkips}|{SurfaceFrameComposer.ComposeAborted}|" +
            $"{pumpBeats}|{pumpCards}|{SurfaceEngineFramePump.CacheHits}|{SurfaceEngineFramePump.PortCalls}|" +
            $"{SurfaceEngineFramePump.RenderRequests}|{frameDelivered}|{freshDelivered}|" +
            $"{Strategy.SurfaceHosting.SurfaceFrameHealth.PresentationEntries}|" +
            $"{Strategy.SurfaceHosting.SurfaceFrameHealth.PaintedBlits}|{presentRequests}|" +
            $"{generations.OpenCount}|{generations.OpenOldest}|{generations.OpenNewest}|{generations.LastComposed}|" +
            $"{generations.LastDelivered}|{generations.Delivered}|{generations.Superseded}|{generations.Abandoned}|" +
            $"{generations.LastAbandonCause}|{generations.IdentityHolds}|{(present is { } pr ? pr.ComposeSuppressedRetries : 0)}|" +
            $"{Strategy.SurfaceHosting.SurfaceFrameRefreshRenderer.FingerprintSameBeats + DeliveryFingerprintSameCount}|" +
            $"{DeliverySupersededCount}|{SurfaceFrameComposer.LastGlassSlotOn}|{SurfaceFrameComposer.LastGlassSlotOff}|" +
            $"{SurfaceFrameComposer.LastGlassSlotOffReasons}|{glassSlots}");

        var accountKey = "surface.frame.account.v2|" + _windowId;
        if (Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(
                accountKey,
                fingerprint,
                FrameAccountHeartbeatMs,
                force: false,
                minIntervalMs: 0,
                out long suppressedFromGate))
        {
            _accountHasEmittedGlassSlots = true;
            _lastAccountEmittedGlassSlots = glassSlots;

            FrontEndDrivenLog.Log("surface.frame.account.v2", new
            {
                window = _windowId,
                counterScope = "mixed",
                counterScopes = "advance=window;compose=process;present=form;frameDelivered=process;generations=window",
                elapsedMs = sinceMountMs,
                deltaWindowMs,
                // 推进协议：累计决策 + 最近 10 秒采样增量。
                advance,
                hold,
                halt,
                deltaAdvance,
                deltaHold,
                deltaHalt,
                haltTransitions = _frameAdvance.HaltTransitions,
                repeatedHaltDecisions = _frameAdvance.RepeatedHaltDecisions,
                unresolvedAtHalt = _frameAdvance.UnresolvedAtHalt,
                haltMissingFaces = _frameAdvance.HaltMissingFaces,
                haltSignature = _frameAdvance.HaltSignature,
                // 合成入口账：进入 / 真合成 / 输入等价跳过 / 未到记账点即退出。
                composeEntries,
                composed,
                composeSkips,
                composeAborted = SurfaceFrameComposer.ComposeAborted,
                deltaComposeEntries,
                deltaComposed,
                deltaComposeSkips,
                // 帧泵账：拍数 / 卡-拍数 / 缓存命中卡数 / 真正跨边界调用数 / 跨边界提交卡数。
                pumpBeats,
                pumpCards,
                pumpCacheHits = SurfaceEngineFramePump.CacheHits,
                pumpBoundaries = SurfaceEngineFramePump.PortCalls,
                pumpSubmits = SurfaceEngineFramePump.RenderRequests,
                deltaPumpBeats,
                deltaPumpCards,
                // 上屏账：有可上屏图 / 其中新合成 / 上屏段入口 / 真实落笔 / 本窗口上屏申请。
                frameDelivered,
                freshDelivered,
                presentEntries = Strategy.SurfaceHosting.SurfaceFrameHealth.PresentationEntries,
                paintedBlits = Strategy.SurfaceHosting.SurfaceFrameHealth.PaintedBlits,
                presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests),
                deltaFrameDelivered,
                deltaPresentRequests,
                // 合成 → 上屏差额的可对账分解（进程级累计）。
                processComposeGap = composed - freshDelivered,
                processComposeGapReused = frameDelivered - freshDelivered,
                // 代次关联账：未闭合集合 + 最近合成/上屏代次 + 取代/放弃计数。
                composeOpen = generations.OpenCount,
                composeOpenOldest = generations.OpenOldest,
                composeOpenNewest = generations.OpenNewest,
                composeGeneration = generations.LastComposed,
                presentGeneration = generations.LastDelivered,
                composedGenerations = generations.Delivered,
                supersededGenerations = generations.Superseded,
                abandonedGenerations = generations.Abandoned,
                abandonedCause = generations.LastAbandonCause,
                generationIdentityHolds = generations.IdentityHolds,
                composeSuppressedRetries = present is { } presentFacts ? presentFacts.ComposeSuppressedRetries : (long?)null,
                fingerprintSame = Strategy.SurfaceHosting.SurfaceFrameRefreshRenderer.FingerprintSameBeats
                                  + DeliveryFingerprintSameCount,
                deliverySuperseded = DeliverySupersededCount,
                // 长逐槽文本只在变化时完整输出；心跳复用短标记。
                glassOn = SurfaceFrameComposer.LastGlassSlotOn,
                glassOff = SurfaceFrameComposer.LastGlassSlotOff,
                glassOffReasons = SurfaceFrameComposer.LastGlassSlotOffReasons,
                glassSlotsChanged,
                glassSlots = glassSlotsChanged ? glassSlots : "unchanged",
                suppressed = suppressedFromGate,
            });
        }

        // B0 帧阶段账：A–G 各阶段 p50/p95 + 拷贝/分配字节 + 计数器，与 surface.frame.account 同窗口同频。
        // 按窗口取走并清零（windowId 维度），不再共享进程级静态窗口。
        var stage = SurfaceFrameStageAccount.Drain(_windowId);
        if (FrameProfileEnabled
            && (stage.ComposeCount > 0 || stage.DeliveredCount > 0 || stage.P50IntervalMs is not null))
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

    /// <summary>就绪超时事实是否已上报（每窗口一次；事实源已上移到呈现运行时）。</summary>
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
    private readonly SurfaceFrameEvidenceWriter _evidenceWriter;
    private RefreshService? _service;

    /// <summary>正在装配的服务（失败回滚用；成功装配后清空）。</summary>
    private RefreshService? _pendingService;
    private bool _attachLogged;

    /// <summary>
    /// 本窗口投影尾随合并闸（作用域 = 本宿主）：窗口收口只清自己的占位，不影响其他窗口的尾随键。
    /// <para>投递仍走 <see cref="UiPost"/> 唯一入口；合并语义与 <c>WinFormsUiPost.PostTail</c> 相同。</para>
    /// </summary>
    private readonly KeyedPostGate _projectionTail = new();

    /// <summary>
    /// 迟到聚拢通道的累计分账（**契约派生**）：拍数 = 渲染器标记本拍聚拢越界但继续；
    /// 交付数 = 这些拍里契约判定 <see cref="RefreshCycleResult.Delivered"/> 为真。
    /// </summary>
    private long _lateGatherBeats;
    private long _lateGatherDelivered;

    /// <summary>累计「聚拢越界但仍继续」的拍数（迟到聚拢通道的使用次数）。</summary>
    /// <remarks>证据写手只读拍起点快照（<see cref="SurfaceFrameEvidenceFacts"/>）；本属性服务健康声明，不是第二写者。</remarks>
    private long LateGatherBeats => Interlocked.Read(ref _lateGatherBeats);

    /// <summary>累计「聚拢越界且契约判定已交付」的次数（迟到交付，不是丢弃）。</summary>
    private long LateGatherDelivered => Interlocked.Read(ref _lateGatherDelivered);

    /// <summary>
    /// 本窗口的卡片几何缓存（跨线程封送的唯一数据源）：把「每帧全表同步采集」收敛为「只算脏控件」。
    /// 只在 UI 线程（控件事件 / Attach / 采集封送体内）改写，刷新线程只读 CanSkip。
    /// </summary>
    private readonly KeyedChangeCache<Control, SurfaceCardGeometry> _cards = new(card => card.Key);

    /// <summary>采集拍内核（层 3）：结算/计数/连续段/健康面/采集证据的唯一实现。</summary>
    private readonly SurfaceCaptureBeat _captureBeat;

    /// <summary>交付内核（层 3）：代际门/指纹去重/单帧单代/增量失效几何的唯一实现。</summary>
    private readonly SurfaceFrameDelivery _delivery;

    private static long _pushes;
    private static long _unchanged;
    private static long _pointerPublishes;
    private static long _pointerKicks;
    private static long _pointerSkips;
    private static long _projectionEchoEvents;
    private static long _projectionFlushes;

    /// <summary>增量交付次数（只失效本帧变更卡 + 变更矩形；判据：静止/单卡变化时本数应占绝大多数）。</summary>
    internal static long DeltaDeliveryCount => SurfaceFrameDelivery.DeltaDeliveryCount;

    /// <summary>全量交付次数（首帧 / 窗口几何变化 / 无卡级增量且指纹变了：整窗体客户区失效）。</summary>
    internal static long FullDeliveryCount => SurfaceFrameDelivery.FullDeliveryCount;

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
        => form is not null && SurfaceHostRegistry.TryGet(form, out var host)
            && host._presentRuntime.ReadyTimeoutReported;

    /// <summary>累计被逐卡失效的控件数（判据分母：单卡变化时应为 Δ 而不是 N）。</summary>
    internal static long InvalidatedCardControlCount => SurfaceFrameDelivery.InvalidatedCardControlCount;

    /// <summary>累计失效像素面积（判据：增量交付的面积应远小于客户区面积 × 交付次数）。</summary>
    internal static long InvalidatedAreaPx => SurfaceFrameDelivery.InvalidatedAreaPx;

    /// <summary>Kick 被在飞一拍的重入闸挡回的次数（这些拍**不**推进已服务序号；账本在 SingleFlightPump）。</summary>
    internal static long KickSkippedCount => WindowRefreshCarrier<Form>.SkippedTotal;

    /// <summary>Kick 真正执行了调度拍的次数（判据：已服务序号只随本数推进，被挡回的拍不再记已服务）。</summary>
    internal static long KickExecutedCount => WindowRefreshCarrier<Form>.ExecutedTotal;

    /// <summary>采集封送超时次数（E-13 兜底：超时即本拍无输入并计数，不再无限等待 UI 线程）。</summary>
    internal static long CaptureTimeoutCount => SurfaceCaptureBeat.CaptureTimeoutCount;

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

    /// <summary>
    /// 被交付代际门拒绝的旧帧数（诊断：应恒为 0 或极小；持续增长 ⇒ 车道内并发交付失控）。
    /// <para>宿主只做静态转发（唯一写点在内核）；禁在本类新增同名计数字段。</para>
    /// </summary>
    internal static long DeliverySupersededCount => SurfaceFrameDelivery.DeliverySupersededCount;

    /// <summary>因同指纹而不再交付的次数（已交付过同一像素；属良性命中，不是丢帧）。</summary>
    internal static long DeliveryFingerprintSameCount => SurfaceFrameDelivery.DeliveryFingerprintSameCount;

    /// <summary>
    /// 采集封送次数（本线判据）：**只在**跨线程 <c>InvokeRequired</c> 分支自增。
    /// <para>判据可失败性：若把自增放回采集函数体内（无论是否封送都 +1），该数会永远等于
    /// <see cref="CaptureCount"/>，无法证明「增量后封送变少」——即指标恒真、不可失败。</para>
    /// <para>宿主只做静态转发（唯一写点在内核）；禁在本类新增同名计数字段。</para>
    /// </summary>
    internal static long CaptureMarshalCount => SurfaceCaptureBeat.CaptureMarshalCount;

    /// <summary>
    /// 跨线程封送尝试次数（成功 + 超时放弃，**唯一**由两个互斥出口各 +1 写入）。
    /// <para>判据：<c>CaptureMarshalAttemptCount = CaptureMarshalCount + CaptureTimeoutCount</c>；
    /// 不成立即说明有第三个写者或漏记了一个出口。</para>
    /// </summary>
    internal static long CaptureMarshalAttemptCount => SurfaceCaptureBeat.CaptureMarshalAttemptCount;

    /// <summary>采集执行次数（含 UI 线程直采与跨线程封送），判据分母：`CaptureCount = MarshalCount + 直采次数`。</summary>
    internal static long CaptureCount => SurfaceCaptureBeat.CaptureCount;

    /// <summary>
    /// 零封送复用次数（与 <see cref="CaptureCount"/> 对照：`CaptureCount + CaptureSkipCount = 采集请求数`）。
    /// </summary>
    internal static long CaptureSkipCount => SurfaceCaptureBeat.CaptureSkipCount;

    /// <summary>累计进入封送的脏控件数（判据「每次封送处理的控件数」，应远小于窗口内卡片总数）。</summary>
    internal static long CaptureDirtyControlCount => SurfaceCaptureBeat.CaptureDirtyControlCount;

    /// <summary>
    /// 累计真正做了 Win32 坐标换算的控件数（精确口径：增量模式下 ≈ 脏控件数，全量模式下 = 已挂控件总数）。
    /// <para>与 <see cref="CaptureMarshalCount"/> 相除即「每次封送处理的控件数」，是本线唯一的放大倍数判据。</para>
    /// </summary>
    internal static long CaptureComputedControlCount => SurfaceCaptureBeat.CaptureComputedControlCount;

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
    internal static void ResetCaptureCounters() => SurfaceCaptureBeat.ResetCounters();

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
        // 每窗证据出口：一事实一 msgId、一 msgId 一闸类别；折叠账按本窗口独立记账。
        _evidence = new WindowEvidenceEmitter(_windowId, SurfaceEvidenceSink.Instance);
        // 构造期不缓存「申请」：像素所有权由呈现模型状态机按证据迁移，申请值每次问唯一计划。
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
            _presentationState,
            AppServiceProvider.Resolve<ISurfaceComposeSubmitter>());
        _layoutSource = new SurfaceLayoutRefreshSource(form);

        // 采集拍与交付内核（层 3）：宿主只提供 WinForms 端口，机制不再留在本类。
        _captureBeat = new SurfaceCaptureBeat(_windowId, _evidence, _renderer, new WinFormsCapturePort(this));
        _delivery = new SurfaceFrameDelivery(_windowId, _store, new WinFormsDeliveryPort(this));
        _presentRuntime = new SurfacePresentModelRuntime(new WinFormsPresentPort(this));
        _sink = new SurfaceFrameRefreshSink(snapshot => _delivery.Deliver(snapshot));

        // 证据写手（层 3）：只做模板投影；宿主注入日志出口与进程级计数事实，机制不再留在本类。
        _evidenceWriter = new SurfaceFrameEvidenceWriter(
            _windowId,
            _evidence,
            SurfaceEvidenceSink.Instance,
            _renderer,
            () => LogCollapser.ConsumeSuppressed())
        {
            PointerPublishCountSource = () => PointerPublishCount,
            CaptureMarshalCountSource = () => CaptureMarshalCount,
        };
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
    internal static long EnsureAttemptCount => SurfaceHostRegistry.EnsureAttemptCount;

    /// <summary>帧宿主启动失败次数（诊断；静默跳过已消除）。</summary>
    internal static long EnsureFailureCount => SurfaceHostRegistry.EnsureFailureCount;

    /// <summary>最近一次宿主启动判定（ready / deferred:&lt;原因&gt; / &lt;失败原因&gt;）。</summary>
    internal static string LastEnsureReason => SurfaceHostRegistry.LastEnsureReason;

    /// <summary>仍待窗口就绪的控件数（诊断）。</summary>
    internal static int PendingEnsureCount => SurfaceHostRegistry.PendingEnsureCount;

    /// <summary>通用帧宿主入口：控件尚未挂进窗口/句柄未就绪 ⇒ 登记延迟重试并记录原因。</summary>
    internal static void EnsureFor(Control? control) => SurfaceHostRegistry.EnsureFor(control);

    /// <summary>确保窗口宿主存在并起表（幂等；UI 线程调用）。失败不静默：返回原因，不回读全局上一笔。</summary>
    internal static SurfaceRefreshHost? Ensure(Form? form, out string reason)
    {
        if (form is null || form.IsDisposed)
        {
            reason = form is null ? "form-null" : "form-disposed";
            SurfaceHostRegistry.RecordEnsureFailure(reason, form, null);
            return null;
        }

        reason = string.Empty;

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
            reason = "ui-card-plan-unavailable:Card 计划未装载，呈现模型无事实来源";
            SurfaceHostRegistry.RecordEnsureFailure(reason, form, null);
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

        if (!SurfaceHostRegistry.TryGet(form, out var host))
        {
            try
            {
                host = new SurfaceRefreshHost(form);
                SurfaceHostRegistry.Add(form, host);
            }
            catch (Exception ex)
            {
                reason = "factory-failed:" + ex.GetType().Name;
                SurfaceHostRegistry.RecordEnsureFailure(reason, form, ex);
                return null;
            }
        }

        try
        {
            host.Attach();
        }
        catch (Exception ex)
        {
            reason = "attach-failed:" + ex.GetType().Name;
            SurfaceHostRegistry.RecordEnsureFailure(reason, form, ex);
            return null;
        }

        if (!host._attachLogged)
        {
            host._attachLogged = true;
            SurfaceHostRegistry.NoteReady();
            FrontEndDrivenLog.Log("surface.frame.host_ready", new
            {
                window = host._windowId,
                tickMs = 1000,
                uiThread = System.Environment.CurrentManagedThreadId,
                messageLoop = Application.MessageLoop,
                // 显式呈现模型：不再靠 surface-volume:verified 反推窗口走的是哪条路径。
                // intent = 申请的路径（唯一计划裁决）；model = 当前生效的像素所有者（由证据迁移）。
                presentIntent = SurfacePresentModelText.Of(ComposedIntent),
                presentModel = ((SurfacePresentModel)host._presentRuntime.Model).ToString().ToLowerInvariant(),
                // 申请档的唯一来源 = Card 计划：指纹与 Card 计划对账，禁据日志反推第二份声明。
                planFingerprint = UiRenderPlanRuntime.Current.Fingerprint,
            });
        }
        reason = "ready";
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

        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host))
        {
            return new SurfaceSnapshotLookup(SurfaceSnapshotKind.NoHost, null);
        }

        // 单帧单代：同一 Paint 周期内所有消费方只读**本拍已交付**的那一代（Deliver 换钉）。
        // 旧实现每个控件各自读「当时最新」（后台线程可能已发布下一代）⇒ 同屏出现两个代次的面与几何。
        var snapshot = host._delivery.PaintSnapshot ?? host._store.Read(host._windowId);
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
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;
        host._delivery.NotePaintedGeneration(generation);
    }

    /// <summary>上一个 Paint 周期内出现过的快照代次数（稳态 1；&gt;1 = 同屏混代）。</summary>
    internal static int PaintedGenerationCount
    {
        get
        {
            var total = 0;
            foreach (var pair in SurfaceHostRegistry.All)
            {
                total = Math.Max(total, pair.Value._delivery.PaintedGenerationCount);
            }

            return total;
        }
    }

    /// <summary>累计「一个 Paint 周期内绑定 ≥2 个快照代次」的次数（判据 C：当前应为 0）。</summary>
    internal static long MixedGenerationFrameCount => SurfaceFrameDelivery.MixedGenerationFrameCount;

    /// <summary>
    /// 记录一次逐控件落笔（键）。
    /// <para>只在控件真的画了卡面时调用；父画布 band 不算（band 已按声明序排序，不是 z 序）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="key">卡键（<c>SurfaceAmbient.IdOf</c>）。</param>
    internal static void RecordPaintedOrder(Form? form, string key)
    {
        if (form is null || string.IsNullOrEmpty(key)) return;
        if (!SurfaceHostRegistry.TryGet(form, out var host)) return;
        host._delivery.NotePainted(key);
    }

    /// <summary>
    /// 累计「卡与卡相交、且逐控件落笔序不是声明序的子序列」的周期数（判据 A 的 legacy 口径）。
    /// <para>为什么以「相交」为前提：不相交的卡先后落笔不改变任何像素，此时 z 序不承载叠放语义。
    /// 相交时才必须与 <see cref="SurfaceFrameSnapshot.OrderedKeys"/> 保持单调 —— 这条当前会红。</para>
    /// </summary>
    internal static long OrderMismatchFrameCount => SurfaceFrameDelivery.OrderMismatchFrameCount;

    /// <summary>
    /// 该窗口当前**生效**的呈现模型：true = 整窗合成（控件应退化为命中区）；false = 逐控件自绘。
    /// <para>宿主未建 ⇒ false（未接线的窗口走默认路径，不做任何假设）。</para>
    /// <para>这是 <see cref="SkinDecorator.Attach"/> 判定「新挂上的控件要不要接管自绘」的唯一判据：
    /// 申请 composed 但还没产出过一帧时返回 false，控件必须继续自绘。</para>
    /// </summary>
    internal static bool ComposedWindow(Form? form)
        => form is not null
           && SurfaceHostRegistry.TryGet(form, out var host)
           && host._presentRuntime.Model == (int)SurfacePresentModel.Composed;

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
        foreach (var pair in SurfaceHostRegistry.All)
        {
            if (pair.Value._presentRuntime.Model == (int)SurfacePresentModel.Composed)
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
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;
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
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;
        host._presentRuntime.MarkAttempt();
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
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;
        var now = Environment.TickCount64;
        if (System.Threading.Interlocked.CompareExchange(ref host._frameReadyMs, now, 0) != 0) return;

        host._presentRuntime.MarkFrameReady(now);
    }

    /// <summary>就绪窗口已流逝毫秒（0 = 尚未发生首次合成尝试 ⇒ 本判据不适用，不是「刚超时」）。</summary>
    internal static long PresentAttemptElapsedMs(Form? form)
    {
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return 0;
        return host._presentRuntime.PresentAttemptElapsedMs();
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
    internal static SurfacePresentModelRuntime.PresentAttemptPhase EvaluatePresentAttempt(Form? form, long mountedMs)
    {
        if (form is null) return SurfacePresentModelRuntime.PresentAttemptPhase.NotAttempted;

        if (!SurfaceHostRegistry.TryGet(form, out var host))
        {
            // E10：无宿主账本 ≠「尝试中」。旧实现把「账本缺失」并进 Attempting，等于永不判定「从未尝试」、
            // 也永不告警——结论与事实相反。账本缺失是「未尝试」的最强形态：EnsureFor 从未执行过（或宿主已释放）。
            if (!form.Visible) return SurfacePresentModelRuntime.PresentAttemptPhase.NotAttempted;

            var noLedgerElapsed = Environment.TickCount64 - mountedMs;
            if (noLedgerElapsed < NeverAttemptedTimeoutMs) return SurfacePresentModelRuntime.PresentAttemptPhase.NotAttempted;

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

            return SurfacePresentModelRuntime.PresentAttemptPhase.AttemptExpired;
        }

        if (host._presentRuntime.EpochMs != 0) return SurfacePresentModelRuntime.PresentAttemptPhase.Attempting;
        if (!form.Visible) return SurfacePresentModelRuntime.PresentAttemptPhase.NotAttempted;

        var elapsed = Environment.TickCount64 - mountedMs;
        if (elapsed < NeverAttemptedTimeoutMs) return SurfacePresentModelRuntime.PresentAttemptPhase.NotAttempted;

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

        return SurfacePresentModelRuntime.PresentAttemptPhase.AttemptExpired;
    }

    private void ObservePresentCore(bool composed)
    {
        if (composed) _delivery.NotePresentSucceeded();
        _presentRuntime.Observe(composed);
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
        if (!SurfaceHostRegistry.TryGet(form, out var host)) return;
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
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;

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
        _evidenceWriter.NoteDirty(reason);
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
        if (!SurfaceHostRegistry.TryGet(form, out var host)) return;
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
        if (form is null || !SurfaceHostRegistry.TryGet(form, out var host)) return;
        host._store.Release(snapshot.WindowId, snapshot.Generation);
    }

    /// <summary>整窗上屏后的释放入口（合成路径没有控件级绘制回调，故按窗体释放）。</summary>
    internal static void ReleaseConsumed(Form? form, SurfaceFrameSnapshot? snapshot)
    {
        if (snapshot is null || form is null) return;
        if (!SurfaceHostRegistry.TryGet(form, out var host)) return;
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
        _evidenceWriter.UiThreadId = _uiThreadId;
        _evidenceWriter.ResetDeltas();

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

    /// <summary>上一次发布的悬停卡键（null = 指针不在任何卡上；相位变化的比较基准）。</summary>
    private string? _lastHoverKey;

    /// <summary>上一次发布的按下态（与 <see cref="_lastHoverKey"/> 一起构成交互相位）。</summary>
    private bool _lastHoverDown;

    /// <summary>因交互相位变化而踢帧的次数（与光斑命中踢帧分开记账）。</summary>
    private static long _pointerStateKicks;

    /// <summary>交互相位踢帧计数（resize 之外，hover/down 是否真的推动了帧，用它复算）。</summary>
    internal static long PointerStateKickCount => System.Threading.Interlocked.Read(ref _pointerStateKicks);

    /// <summary>UI 线程真实 id（Attach 时在 UI 线程捕获；组合根已装配时取其记录值）。</summary>
    private int _uiThreadId;

    /// <summary>
    /// 本窗口拍序（每拍 +1，拍起点赋值）。它是「同一拍」的唯一分组键：
    /// 帧代次由合成产出，拍序由拍起点分配，两者一起构成 <see cref="FrameIdentity"/>。
    /// </summary>
    private long _pumpSeq;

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
            _evidenceWriter.NotePointerHits(0, 0);
        }
        else
        {
            var crossing = previousEmitter is null;
            if (!crossing)
            {
                var hits = CountPointerHitCards(in pointerEmitter, out var dirty);
                _evidenceWriter.NotePointerHits(hits, dirty);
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
                _evidenceWriter.NotePointerHits(PointerGeometryUnknown, PointerGeometryUnknown);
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
    /// Surface 工作提交面（惰性解析）：组合根可能晚于本宿主构造，故不缓存 null。
    /// 消费者不持有任何车道或票据构造能力。
    /// </summary>
    private static ISurfaceComposeSubmitter? Submitter => AppServiceProvider.Resolve<ISurfaceComposeSubmitter>();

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
    internal const int CaptureMarshalTimeoutMs = SurfaceCaptureBeat.CaptureMarshalTimeoutMs;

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

        var submitter = Submitter;
        if (submitter is not null && submitter.IsAvailable(ThreadLane.Refresh))
        {
            _ = SubmitKickAsync(submitter, service);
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
    private async Task SubmitKickAsync(ISurfaceComposeSubmitter submitter, RefreshService service)
    {
        WorkResult result;
        try
        {
            result = await submitter.SubmitRefreshAsync(
                _windowId,
                _windowId,
                TimeSpan.FromMilliseconds(KickExecutionBudgetMs),
                _ => new ValueTask(KickAsync(service))).ConfigureAwait(false);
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
                if (string.Equals(_evidenceWriter.DirtyReason, "pointer", StringComparison.Ordinal))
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
        _delivery.ResetBeat();
        _captureBeat.ResetBeat();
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
        _evidenceWriter.EmitCollapseAccount();
        // 迟到聚拢的交付证据只能由契约盖章：本拍标记越界 ∧ 本拍契约判定已交付 ⇒ 迟到交付（不是丢弃）。
        if (gatherLate)
        {
            System.Threading.Interlocked.Increment(ref _lateGatherBeats);
            if (result.Delivered) System.Threading.Interlocked.Increment(ref _lateGatherDelivered);
        }

        // 一拍事实一次取齐：写手只做模板投影，不再回读宿主可变字段。
        var evidenceFacts = new SurfaceFrameEvidenceFacts(
            _captureBeat.TickCapturedCards,
            LateGatherBeats,
            LateGatherDelivered,
            _delivery.LastDeliverMs,
            SurfacePresentHost.FactsOf(_form));
        _evidenceWriter.EmitCycle(result, identity, cycleStarted, rendered, gatherLate, evidenceFacts);
        // 「合成在哪个线程」是低频稳定事实：独立成 1 秒窗口证据行，不塞进每帧 timing（模板禁增删占位符）。
        _evidenceWriter.EmitComposeThread(identity, rendered);
        // 采集封送等待同理：已从 gatherMs/预算里拆出，单独 1 秒窗口可读。
        _evidenceWriter.EmitCaptureWait(identity, _captureBeat.TickMarshal);
        // 相位账：九相位「跑了/没跑 + 为什么」的唯一低频出口（含未结账拍，见 EmitPhaseAccount）。
        _evidenceWriter.EmitPhaseAccount(identity);
        return result.Outcome != RefreshOutcome.Failed;
    }

    /// <summary>渲染器取数入口：转发到采集拍内核（载体只保留本句接线）。</summary>
    private SurfaceCaptureAttempt CaptureInput() => _captureBeat.CaptureInput();

    private void Detach()
    {
        var report = _carrier.Detach(ApplyDetachEffects);
        // 未装配也要收口：构造期订阅的几何事件不由装配闸管，必须与收口副作用对称清零。
        if (report.Outcome == CarrierDetachOutcome.NotAttached) ApplyDetachEffects();
        // 收口后清空**本窗口**的尾随占位：句柄销毁后未执行的尾随动作不会再回来。
        // 不再调用进程级 UiPost.ResetTail()——那会释放其他存活窗口的键占位，跨窗口互相干扰。
        _projectionTail.Clear();
        // 窗口结束即摘除宿主注册：此后 LookupSnapshot/ScopeOf/StateOf 不再返回已收口宿主。
        SurfaceHostRegistry.Remove(_form);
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
        // 先摘掉本拍快照钉再释放帧：否则 LookupSnapshot 仍会返回已 ReleaseFrames 的帧，
        // 窗口关闭后的绘制/探针读位图即 use-after-dispose。
        _delivery.Reset();
        if (PendingEnsureCount == 0) SurfaceHostRegistry.UnhookIdleIfIdle();

        // 窗口结束：提交面统一清理 Frame/Present/Refresh/Eval 的代次账（只清记账，不取消在飞项）。
        Submitter?.ForgetWindow(_windowId);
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

    /// <summary>呈现模型运行时的 WinForms 端口实现（接管/归还绘制、标脏、裁决发布）。</summary>
    private sealed class WinFormsPresentPort : SurfacePresentModelRuntime.IPort
    {
        private readonly SurfaceRefreshHost _host;

        internal WinFormsPresentPort(SurfaceRefreshHost host) => _host = host;

        public void ReadMissKey(out long generation, out long attempt)
        {
            if (LookupSnapshot(_host._form).Snapshot is { } snapshot)
            {
                generation = snapshot.Generation;
                attempt = long.MinValue;
            }
            else
            {
                generation = long.MinValue;
                attempt = SurfacePresentHost.FactsOf(_host._form)?.PresentRequests ?? 0L;
            }
        }

        public void InvalidateFingerprint() => _host._delivery.InvalidateFingerprint();

        public void EnterComposed() => SkinDecorator.EnterComposedWindow(_host._form);

        public void ExitComposed() => SkinDecorator.ExitComposedWindow(_host._form);

        public void ReportModel(SurfacePresentModel from, SurfacePresentModelDecision decision)
            => _host.ReportPresentModel(from, decision);

        public bool HasFallbacks => Volatile.Read(ref _presentModelFallbacks) > 0;

        public void ReportFallback(bool deliveryMissStalled)
        {
            Interlocked.Increment(ref _presentModelFallbacks);
            JudgmentHub.Publish(JudgmentFact.Fail(
                "surface",
                "present-model",
                "surface-present-model-fallback",
                deliveryMissStalled
                    ? $"整窗合成已接管却连续 {SurfacePresentModelRuntime.DeliveryMissLimit} 拍无一次成功上屏，像素所有权退回 legacy（控件恢复自绘）"
                    : $"整窗合成已接管却连续 {SurfacePresentModelMachine.StallTimeoutMs}ms 无产出，像素所有权退回 legacy（控件恢复自绘）"));
        }

        public void ReportReadyTimeout()
            => JudgmentHub.Publish(JudgmentFact.Fail(
                "surface",
                "present-model",
                "surface-present-ready-timeout",
                $"自首个可上屏帧起 {SurfacePresentModelMachine.ReadyTimeoutMs}ms 未能上屏：呈现模型暂保持 legacy（控件继续自绘）；之后若仍有成功合成仍会接管（引擎预热期不计入本预算）"));

        public void MarkDirty(string reason) => _host.MarkWindowDirty(reason);
    }

    /// <summary>采集拍的 WinForms 端口实现（能力注入；不改原线程边界）。</summary>
    private sealed class WinFormsCapturePort : SurfaceCaptureBeat.ISurfaceCapturePort
    {
        private readonly SurfaceRefreshHost _host;

        internal WinFormsCapturePort(SurfaceRefreshHost host) => _host = host;

        public SurfaceCaptureAbsence? WindowAbsence => SkinDecorator.WindowAbsenceOf(_host._form);

        public bool RequireMarshal => _host._form.InvokeRequired;

        public IAsyncResult BeginInvokeOnUi(Action action) => _host._form.BeginInvoke(action);

        public void EndInvokeOnUi(IAsyncResult ar) => _host._form.EndInvoke(ar);

        public void BeginCapturePass()
        {
            _host._cards.BeginPass();
            if (ForceFullCapture) _host._cards.MarkFull();
        }

        public bool CanSkip => _host._cards.CanSkip;

        public int DirtyCount => _host._cards.DirtyCount;

        public bool IsFull => _host._cards.IsFull;

        public int LastComputed => _host._cards.LastComputed;

        public SurfaceCaptureAttempt CaptureOnUi() => SkinDecorator.CaptureAttempt(_host._form, _host._cards);

        public SurfaceFrameInput? LastUsableInput => _host._renderer.LastUsableInput;

        public SurfaceFrameInput ReuseWithLiveFacts(SurfaceFrameInput reusable)
            => reusable with
            {
                Pointer = ReadPointerSample(),
                Backdrop = SurfaceWindowBackdropSource.Current(_host._form),
            };

        public long BackdropAgeMs => SurfaceWindowBackdropSource.LastAgeMs(_host._form);

        public Strategy.SurfaceHosting.Present.PresentFacts? Present => SurfacePresentHost.FactsOf(_host._form);

        public long PaintedGenerationCount => SurfaceRefreshHost.PaintedGenerationCount;

        public long MixedGenerationFrameCount => SurfaceRefreshHost.MixedGenerationFrameCount;

        public long OrderMismatchFrameCount => SurfaceRefreshHost.OrderMismatchFrameCount;

        public int? LastPaintedOverlapPairs => _host._delivery.LastPaintedOverlapPairs;
    }

    /// <summary>交付内核的 WinForms 端口实现（失效/投递/上屏请求仍在此线程边界执行）。</summary>
    private sealed class WinFormsDeliveryPort : SurfaceFrameDelivery.ISurfaceFrameDeliveryPort
    {
        private readonly SurfaceRefreshHost _host;

        internal WinFormsDeliveryPort(SurfaceRefreshHost host) => _host = host;

        public bool RequiresUiPost => _host._form.InvokeRequired;

        public bool CanDeliver => !_host._form.IsDisposed && _host._form.IsHandleCreated;

        public bool Post(Action action, string reason) => UiPost.Post(_host._form, action, reason).Accepted;

        public bool ComposedModel
            => _host._presentRuntime.Model == (int)SurfacePresentModel.Composed;

        public ChangeProjection Projection => _host._cards.Projection;

        public void InvalidateAll() => _host._form.Invalidate(invalidateChildren: false);

        public void InvalidateRegion(Rectangle region) => _host._form.Invalidate(region, invalidateChildren: false);

        public void InvalidateCards(string[] keys) => SkinDecorator.InvalidateCards(_host._form, keys);

        public void RequestPresent() => SurfacePresentHost.RequestPresent(_host._form);

        public void SeedPointer(SurfacePointerState pointer) => _host.PublishPointer(pointer);

        public void AdvanceFrame(SurfaceFrameSnapshot snapshot) => _host.AdvanceFrame(snapshot);
    }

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

