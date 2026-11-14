#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using Common.Diagnostics;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 呈现意图的**独立求值点与独立驱动点**（UI 线程心跳；不要求「先合成成功」，也不寄生在交付出路上）。
/// <para>为什么需要它：`申请 composed → 是否生效` 原本只在 <see cref="SurfacePresentHost"/> 的
/// <c>EnsureComposite</c> 内求值，而它只被「帧交付」与「窗体 Paint」调用；两者都不发生时，
/// 越不合成越产不出「没合成」的证据（就绪超时与三个 present 计数行整段静默，2026-11-14 实证）。</para>
/// <para>每拍做四件事，互不依赖：①读四个计数并落 <c>surface.frame.present_tick</c>（不依赖采集成功）；
/// ②未生效时把「本拍无合成」交给状态机求值（就绪超时因此可在零合成下产出）；
/// ③未生效且窗口可见时驱动一次合成尝试（申请进入 composed 的第二个驱动点）；
/// ④申请长期未兑现时落一条带归因与迁移条件的告警（每窗口一次）。</para>
/// <para>边界：本类不写像素、不迁移模型（唯一迁移写点仍是 <c>ObservePresent</c>），
/// 也不在已 composed 时回报事实 —— 静止期没有新代次是合法的，stall 退回仍只由交付出口裁决。</para>
/// </summary>
internal static class SurfacePresentWatch
{
    /// <summary>心跳周期（毫秒）：观测与驱动同频；与刷新表拍（1000ms）同值但互不依赖。</summary>
    internal const int TickMs = 1000;

    /// <summary>
    /// 进入 composed 的唯一迁移条件（告警字段用的固定文案；条件本身由状态机实现，不在此处判定）。
    /// </summary>
    internal const string MigrationCondition =
        "EnsureComposite 成功合成一次（composedPresents 由 0 → ≥1 即触发 ObservePresent(composed:true)）；申请本身不迁移模型";

    /// <summary>链路归因码（有限表；表见 <see cref="Classify"/>，未命中为 <see cref="ChainCode.RequestNoOutcome"/>）。</summary>
    internal static class ChainCode
    {
        /// <summary>已有成功合成（生效侧证据存在）。</summary>
        internal const string Composed = "composed";

        /// <summary>既无帧交付、也无心跳驱动：帧管线未产出，本拍也没有驱动过一次。</summary>
        internal const string NoDrive = "no-drive";

        /// <summary>只有心跳驱动、仍无合成：驱动到了，但没有可用快照/内容。</summary>
        internal const string DriveNoContent = "drive-no-content";

        /// <summary>交付已发生但上屏请求为 0：BeginInvoke 未被执行（UI 未泵 / 句柄已毁 / 消息被吞）。</summary>
        internal const string DeliveryNotRequested = "delivery-not-requested";

        /// <summary>请求已进入 EnsureComposite，但内容为空（无宿主 / 无快照 / 快照无内容）。</summary>
        internal const string RequestNoContent = "request-no-content";

        /// <summary>请求进了 RequestPresent 但未到 EnsureComposite 出口（客户区为 0 等早退）。</summary>
        internal const string RequestNoOutcome = "request-no-outcome";

        /// <summary>
        /// 本窗口**已无呈现账本**（未挂载或已 Detach 摘除）：本拍没有任何可判定的呈现事实。
        /// <para>与 <see cref="NoDrive"/> 的区别：后者是「账本在、没人驱动」，本码是「账本不在」——
        /// 两者不可合并，否则摘除后的读数会被当成「从未驱动」（2026-11-14 实证）。</para>
        /// </summary>
        internal const string LedgerDetached = "ledger-detached";
    }

    private static readonly Dictionary<Form, State> Watches = new();

    /// <summary>挂载心跳（同一窗体幂等；UI 线程，随 <see cref="SurfacePresentHost.Attach"/> 一起发生）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Start(Form form)
    {
        if (form.IsDisposed || Watches.ContainsKey(form)) return;

        var state = new State { StartedMs = Environment.TickCount64 };
        var timer = new System.Windows.Forms.Timer { Interval = TickMs };
        state.Handler = (_, _) => Tick(form, state);
        timer.Tick += state.Handler;
        state.Timer = timer;
        Watches.Add(form, state);
        timer.Start();

        // 挂载即求值一次：首个证据不推迟到一个完整周期（就绪时限的到期点应尽快被看见）。
        Tick(form, state);
    }

    /// <summary>摘除心跳（幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Stop(Form form)
    {
        if (!Watches.Remove(form, out var state)) return;
        if (state.Timer is { } timer)
        {
            timer.Stop();
            if (state.Handler is not null) timer.Tick -= state.Handler;
            timer.Dispose();
        }

        state.Handler = null;
        state.Timer = null;
        LogEmissionGate.ReleaseScope(state.EmissionScope);
    }

    /// <summary>一次判定的输入事实（进程级累计计数 + 本窗口心跳驱动数）。</summary>
    private readonly record struct Facts(
        long PresentRequests,
        long ComposedPresents,
        long EmptyPresents,
        long ComposedDeliveries,
        long WatchDrives);

    /// <summary>
    /// 链路归因（**纯函数**：只看计数，表驱动，未命中显式 default）。
    /// <para>顺序即优先级：合成成功是终态证据；其后按「有没有人驱动 → 交付有没有被执行 → 内容是否为空」逐环定位断点。</para>
    /// </summary>
    /// <param name="facts">本拍采样事实。</param>
    /// <returns>归因码（<see cref="ChainCode"/> 之一）。</returns>
    private static string Classify(in Facts facts)
    {
        if (facts.ComposedPresents > 0) return ChainCode.Composed;
        if (facts.ComposedDeliveries == 0 && facts.WatchDrives == 0 && facts.EmptyPresents == 0)
        {
            return ChainCode.NoDrive;
        }

        if (facts.ComposedDeliveries == 0) return ChainCode.DriveNoContent;
        if (facts.PresentRequests == 0) return ChainCode.DeliveryNotRequested;
        if (facts.EmptyPresents > 0) return ChainCode.RequestNoContent;
        return ChainCode.RequestNoOutcome;
    }

    private static void Tick(Form form, State state)
    {
        if (form.IsDisposed || !form.IsHandleCreated) return;

        var now = Environment.TickCount64;
        var composed = SurfaceRefreshHost.ComposedWindow(form);

        // 采样在驱动之前：本行报「本拍开始时」的事实，逐拍差分即可复算增量。
        // 三项呈现计数与交付数都按**本窗口**读（进程累计按窗口发布会把别的窗口算进来）。
        var present = SurfacePresentHost.FactsOf(form);

        // 账本缺席（未挂载/已摘除）⇒ 本拍没有呈现事实：走独立出口 ledger-detached，
        // 三个计数在日志里渲染为 absent（**不是 0**），且不参与任何就绪判定。
        var hasLedger = false;
        var facts = new Facts(0, 0, 0, SurfaceRefreshHost.ComposedDeliveryCountOf(form), Interlocked.Read(ref state._drives));
        if (present is { } ledger)
        {
            hasLedger = true;
            facts = new Facts(
                ledger.PresentRequests,
                ledger.ComposedPresents,
                ledger.EmptyPresents,
                SurfaceRefreshHost.ComposedDeliveryCountOf(form),
                Interlocked.Read(ref state._drives));
        }

        var chain = hasLedger ? Classify(in facts) : ChainCode.LedgerDetached;

        // ②.前 独立判据：挂载后一直没有首次尝试 ⇒ UI 从未给过管线机会。
        // 与 ready-timeout 分列：本判据回答「没机会」，ready-timeout 回答「有机会但 4s 无产出」。
        // 三态由 SurfaceRefreshHost.EvaluatePresentAttempt 统一给出（未尝试 / 尝试中 / 尝试超时），不压成 bool。
        SurfaceRefreshHost.EvaluatePresentAttempt(form, state.StartedMs);

        // ② 独立求值：只在「未生效且从未合成过」时回报。已生效时不回报（静止期无新代次会被读成 stall）；
        // 曾合成过后退回 legacy 时也不回报 —— 就绪超时的前提是「从未产出过一帧」，否则会把
        // stall 退回误标成 ready-timeout（两件事各有各的出口）。
        if (hasLedger && !composed && facts.ComposedPresents == 0) SurfaceRefreshHost.ObservePresent(form, composed: false);

        // ③ 独立驱动：窗口可见且未生效 ⇒ 尝试一次合成；空内容只记账，不整窗失效。
        var drove = false;
        if (!composed && form.Visible && SurfacePresentHost.DrivePresent(form))
        {
            Interlocked.Increment(ref state._drives);
            drove = true;
        }

        var sinceMountMs = now - state.StartedMs;
        FrontEndDrivenLog.Log("surface.frame.present_tick", new
        {
            window = SurfaceAmbient.IdOf(form),
            intent = "composed",
            model = composed ? "composed" : "legacy",
            presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests),
            composedPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.ComposedPresents),
            emptyPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.EmptyPresents),
            composedDeliveries = facts.ComposedDeliveries,
            // watchDrives：本窗口累计驱动拍数。**0 = 尚未发生任何尝试**（就绪计时未起，属正常初态），
            // 不是「驱动异常/丢拍」；>0 = 已有尝试，就绪判据由 surface-present-ready-timeout 接管。
            watchDrives = facts.WatchDrives,
            sinceMountMs,
            chain,
            drove,
            // 计数口径如实标注：本行四项都是本窗口账（差分即本窗口增量）。
            counterScope = "window",
        });

        // ④ 长期并存告警（每窗口一次）：申请 ≠ 生效必须有名有姓，不许无声共存。
        // 裁决本身仍是状态机的 surface-present-ready-timeout（本行只补归因与迁移条件，不另立判据）。
        // 两个钟都要满：挂载满时限 **且** 首次尝试满时限 —— 只满足前者时是「还没等到机会」，
        // 那是 present-never-attempted 的语义，不是「申请未兑现」。
        if (hasLedger
            && !composed
            && facts.ComposedPresents == 0
            && sinceMountMs >= SurfacePresentModelMachine.ReadyTimeoutMs
            && SurfaceRefreshHost.PresentAttemptElapsedMs(form) >= SurfacePresentModelMachine.ReadyTimeoutMs
            && LogEmissionGate.ShouldEmitOnce(state.EmissionScope, "surface.frame.present_unfulfilled"))
        {
            FrontEndDrivenLog.Log("surface.frame.present_unfulfilled", new
            {
                window = SurfaceAmbient.IdOf(form),
                intent = "composed",
                model = "legacy",
                sinceMountMs,
                chain,
                presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests),
                composedPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.ComposedPresents),
                emptyPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.EmptyPresents),
                composedDeliveries = facts.ComposedDeliveries,
                watchDrives = facts.WatchDrives,
                verdict = "surface-present-ready-timeout",
                migrationCondition = MigrationCondition,
            });
        }
    }

    /// <summary>每窗口心跳状态（只由 UI 线程读写）。</summary>
    private sealed class State
    {
        /// <summary>心跳计时器（UI 线程消息泵驱动）。</summary>
        internal System.Windows.Forms.Timer? Timer { get; set; }

        /// <summary>计时器回调（摘除时解绑）。</summary>
        internal EventHandler? Handler { get; set; }

        /// <summary>挂载时刻（TickCount64；只作 sinceMountMs 证据，**不**是就绪时限起点）。</summary>
        internal long StartedMs { get; set; }

        /// <summary>心跳驱动合成的次数（与交付驱动分开记账）。外层类读写，故 internal（State 本身不外泄）。</summary>
        internal long _drives;

        /// <summary>
        /// 本挂载实例的发射作用域（「每窗口一次」告警的一次性状态寄存在发射闸里；
        /// Stop 即回收 ⇒ 重新挂载是一条新的心跳生命周期，与旧标志「新 State 即新标志」等价）。
        /// </summary>
        internal string EmissionScope { get; } = "present-watch|" + Interlocked.Increment(ref _scopeSequence);

        private static long _scopeSequence;
    }
}
