#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using Common.Diagnostics;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using Strategy.SurfaceHosting.Present;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 呈现意图的**独立求值点与独立驱动点**（UI 线程心跳；不要求「先合成成功」，也不寄生在交付出路上）。
/// <para>为什么需要它：`申请 composed → 是否生效` 原本只在 <see cref="SurfacePresentHost"/> 的
/// <c>EnsureComposite</c> 内求值，而它只被「帧交付」与「窗体 Paint」调用；两者都不发生时，
/// 越不合成越产不出「没合成」的证据（就绪超时与三个 present 计数行整段静默，2026-11-14 实证）。</para>
/// <para>每拍做四件事，互不依赖：①读写本拍账本位移并落 <c>surface.frame.present_tick</c>
/// （<c>chain</c> 只由本拍位移派生）；②未生效时把「本拍无合成」交给状态机求值（就绪超时因此可在零合成下产出）；
/// ③未生效且窗口可见时驱动一次合成尝试（申请进入 composed 的第二个驱动点）；
/// ④申请长期未兑现时落一条带归因与迁移条件的告警（每窗口一次）。</para>
/// <para>「本拍走到了哪一段」= 本拍前后两次账本快照的位移（同一本账、同一线程，差分精确）；
/// 累计量（<c>composedPresents</c> 等）只回答「曾经有没有成功过」，不参与 <c>chain</c> ——
/// 旧实现用累计量判本拍，一旦成功过就永远报 composed（一张永不报警的仪表）。</para>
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
        "EnsureComposite 成功合成一次（本账合成数由 0 → ≥1 即触发 ObservePresent(composed:true)）；申请本身不迁移模型";

    /// <summary>
    /// 本拍链路归因码（有限表；表见 <see cref="Classify"/>）。取值只描述**本拍位移**，不描述历史。
    /// </summary>
    internal static class ChainCode
    {
        /// <summary>本拍新合成并上屏（走到「合成」阶段）。</summary>
        internal const string Composed = "composed";

        /// <summary>本拍同代复用（有图上屏，但没有新像素：未合成阶段的复用出口）。</summary>
        internal const string Reused = "reused";

        /// <summary>本拍申请了上屏，但窗口没有宿主：不会产出任何帧。</summary>
        internal const string EmptyNoHost = "empty-no-host";

        /// <summary>本拍申请了上屏，但宿主还没有快照。</summary>
        internal const string EmptyNoSnapshot = "empty-no-snapshot";

        /// <summary>本拍申请了上屏，但快照没有内容。</summary>
        internal const string EmptyNoContent = "empty-no-content";

        /// <summary>本拍申请了上屏，但快照几何与控件当前几何不一致：本拍不合成。</summary>
        internal const string EmptyGeometryMismatch = "empty-geometry-mismatch";

        /// <summary>交付驱动申请了上屏，但客户区为 0：没有可落笔的像素。</summary>
        internal const string EmptyNoClient = "empty-no-client";

        /// <summary>本拍既没有上屏申请、也没有帧交付：管线本来就没被要求做事。</summary>
        internal const string NotRequested = "not-requested";

        /// <summary>本拍有帧交付，但上屏段尚未执行（BeginInvoke 未跑到：UI 未泵 / 消息被吞）。</summary>
        internal const string DeliveryPending = "delivery-pending";

        /// <summary>
        /// 本窗口**已无呈现账本**（未挂载或已 Detach 摘除）：本拍没有任何可判定的呈现事实。
        /// <para>与 <see cref="NotRequested"/> 的区别：后者是「账本在、没人驱动」，本码是「账本不在」。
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

    /// <summary>
    /// 本拍链路归因（**纯函数**：只看本拍前后两次账本快照的位移，不看累计量）。
    /// <para>顺序即阶段优先级：合成 → 复用 → 四条空交付出口 → 未申请
    /// （后者再区分「本来没交付」与「交付了但上屏段未执行」）。</para>
    /// </summary>
    /// <param name="before">本拍起点快照（<c>null</c> = 起点无账本）。</param>
    /// <param name="after">本拍结算后的快照（<c>null</c> = 账本缺席）。</param>
    /// <param name="frameDeliveries">本拍区间内帧交付计数的增量（由刷新宿主持有）。</param>
    /// <returns>归因码（<see cref="ChainCode"/> 之一）。</returns>
    private static string Classify(
        PresentFacts? before,
        PresentFacts? after,
        long frameDeliveries)
    {
        // 任一端缺账本都无法归因：不拿 0 当基线（那会把「刚挂载」读成「本拍合成了 N 次」）。
        if (before is not { } priorFacts || after is not { } settled) return ChainCode.LedgerDetached;

        var ledger = settled.Ledger;
        var prior = priorFacts.Ledger;

        if (ledger.Composed > prior.Composed) return ChainCode.Composed;
        if (ledger.Reused > prior.Reused) return ChainCode.Reused;
        if (ledger.EmptyNoHost > prior.EmptyNoHost) return ChainCode.EmptyNoHost;
        if (ledger.EmptyNoSnapshot > prior.EmptyNoSnapshot) return ChainCode.EmptyNoSnapshot;
        if (ledger.EmptyGeometryMismatch > prior.EmptyGeometryMismatch) return ChainCode.EmptyGeometryMismatch;
        if (ledger.EmptyNoContent > prior.EmptyNoContent) return ChainCode.EmptyNoContent;
        if (ledger.EmptyNoClient > prior.EmptyNoClient) return ChainCode.EmptyNoClient;

        // 本拍没有任何上屏申请：区分「本来就没交付」与「交付了但 UI 未执行 BeginInvoke」。
        return frameDeliveries > 0 ? ChainCode.DeliveryPending : ChainCode.NotRequested;
    }

    private static void Tick(Form form, State state)
    {
        if (form.IsDisposed || !form.IsHandleCreated) return;

        var now = Environment.TickCount64;

        // ① 本拍起点：账本与帧交付计数各读一次。驱动之后用同一对读数求差分，
        //    chain 只回答「本拍走到了哪一段」，不携带历史粘滞。
        var before = SurfacePresentHost.FactsOf(form);
        var deliveriesBefore = SurfaceRefreshHost.ComposedDeliveryCountOf(form);

        // ②.前 独立判据：挂载后一直没有首次尝试 ⇒ UI 从未给过管线机会。
        // 与 ready-timeout 分列：本判据回答「没机会」，ready-timeout 回答「有机会但 4s 无产出」。
        // 三态由 SurfaceRefreshHost.EvaluatePresentAttempt 统一给出（未尝试 / 尝试中 / 尝试超时），不压成 bool。
        SurfaceRefreshHost.EvaluatePresentAttempt(form, state.StartedMs);

        // ② 独立求值：只在「未生效且本窗口从未合成过」时回报。已生效时不回报（静止期无新代次会被读成 stall）；
        // 曾合成过后退回 legacy 时也不回报 —— 就绪超时的前提是「从未产出过一帧」，否则会把
        // stall 退回误标成 ready-timeout（两件事各有各的出口）。
        var composedAtStart = SurfaceRefreshHost.ComposedWindow(form);
        if (!composedAtStart && before is { ComposedPresents: 0 }) SurfaceRefreshHost.ObservePresent(form, composed: false);

        // ③ 独立驱动：窗口可见且未生效 ⇒ 尝试一次合成；空内容只记账，不整窗失效。
        // 首个快照落位前不驱动：否则会记一条伪 emptyNoSnapshot 并提前起就绪钟（2026-11-30 01.637 实证）。
        var drove = false;
        if (!composedAtStart
            && form.Visible
            && SurfaceRefreshHost.LookupSnapshot(form).Snapshot is not null
            && SurfacePresentHost.DrivePresent(form))
        {
            Interlocked.Increment(ref state._drives);
            drove = true;
        }

        // ③.后 composed 后的恢复驱动：本拍没有可用的同代合成图（缺失或落后于最新快照）⇒ 主动补一次。
        // 没有这一步，停帧后既不会重新合成，也不会回报缺失（模型永不退 legacy；2026-11-30 归因 C）。
        if (composedAtStart && form.Visible)
        {
            var compositeFresh = SurfacePresentHost.TryGetComposite(form, out _, out var compositeGeneration)
                                 && SurfaceRefreshHost.LookupSnapshot(form).Snapshot is { } live
                                 && live.Generation == compositeGeneration;
            if (!compositeFresh && SurfacePresentHost.DrivePresent(form, allowComposed: true))
            {
                Interlocked.Increment(ref state._drives);
                drove = true;
            }
        }

        // ③.末 帧推进：工作未完成（缺面 / 未结算回读 / 光学未兑现）时，即使已 composed 且合成图同代，
        // 也要造下一拍。预算/进度/停止条件在窗口唯一协议内，本处**每拍只问一次**。
        // 合成入口不再询问协议（单拍单问），因此本拍无论是否驱动过都必须问。
        if (form.Visible) SurfaceRefreshHost.RequestFrameAdvance(form);

        // 周期帧账（10s 窗口）：稳态也落行，回答「造了几拍 / 跳过几拍 / 跨边界几次 / 上屏几帧 / 每槽为什么没进玻璃」。
        SurfaceRefreshHost.EmitFrameAccount(form, now - state.StartedMs);

        // 本拍结算后的读数：账本 / 帧交付 / 模型 / 驱动计数全部取驱动之后的值（一行一时刻，不再前后混采）。
        var present = SurfacePresentHost.FactsOf(form);
        var deliveriesAfter = SurfaceRefreshHost.ComposedDeliveryCountOf(form);
        var composed = SurfaceRefreshHost.ComposedWindow(form);
        var watchDrives = Interlocked.Read(ref state._drives);
        var sinceMountMs = now - state.StartedMs;
        var chain = Classify(before, present, deliveriesAfter - deliveriesBefore);

        // 账本缺席 ⇒ null（绑定期统一产出 absent）；0 只表示真实的零。
        long? deliveriesShown = present is null ? null : deliveriesAfter;
        long? watchDrivesShown = present is null ? null : watchDrives;

        var window = SurfaceAmbient.IdOf(form);
        // 申请值只读唯一渲染计划（SurfaceRefreshHost.CurrentPresentIntentCode 同源）：
        // 旧实现把 intent 写成字面量 "composed"，legacy 窗口同样打印 ⇒ 日志层面假绿（ERR-11）。
        var intent = SurfaceRefreshHost.CurrentPresentIntentCode();
        var presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests);
        var composedPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.ComposedPresents);
        var emptyPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.EmptyPresents);
        var composedDeliveries = SurfacePresentHost.PresentCounterText.Of(deliveriesShown);
        var watchDrivesText = SurfacePresentHost.PresentCounterText.Of(watchDrivesShown);

        // 形状签名 = 分支码（呈现形态 / 链路 / 是否驱动）。
        // 判定/心跳/折叠计数全由闸承担（窗口见 SurfaceLogEmission.ShapeBudgets 的 PresentTickHeartbeatMs）。
        // 计数元组只增不减 ⇒ 忙时每帧都"变化"，进签名等于每帧一行；三计数已由 frame.pipeline.health 承载。
        var shape = string.Join(
            "|",
            SurfacePresentModelText.Of(composed),
            chain,
            drove ? "1" : "0");

        SurfaceLogEmission.EmitOnShape(
            SurfaceLogEmission.PresentTickKey,
            window,
            shape,
            (source, _, suppressed) => SurfaceLogEmission.ReportFolded(window, source, suppressed),
            _ => FrontEndDrivenLog.Log("surface.frame.present_tick", new
            {
                window,
                intent,
                model = SurfacePresentModelText.Of(composed),
                presentRequests,
                composedPresents,
                emptyPresents,
                // 帧交付账由刷新宿主持有（本拍位移已用于 chain）；与三计数同一缺省口径：无账本 ⇒ null ⇒ absent。
                composedDeliveries,
                // watchDrives：驱动之后的值 —— drove=true 的那一拍必须包含本次（旧实现先采样后自增，少记 1）。
                watchDrives = watchDrivesText,
                sinceMountMs,
                chain,
                drove,
                // 计数口径如实标注：本行都是本窗口账（差分即本窗口增量）。
                counterScope = "window",
            }));

        // ④ 长期并存告警（每窗口一次）：申请 ≠ 生效必须有名有姓，不许无声共存。
        // 判据只读**唯一判决点**的既成事实（SurfaceRefreshHost.ObservePresentCore 的 ready-timeout 分支）：
        // 原实现此处用「账本首合成时刻 + ReadyTimeoutMs」再独立算一遍，与状态机起点不同 ⇒ 同一 verdict 两个求值点（D3）。
        // 结构上不可能误发：裁决未发出 ⇒ 本行不发；零客户区在合成段之前就被拒，不置起点。
        if (present is { }
            && SurfaceRefreshHost.ReadyTimeoutReported(form)
            && LogEmissionGate.ShouldEmitOnce(state.EmissionScope, "surface.frame.present_unfulfilled"))
        {
            FrontEndDrivenLog.Log("surface.frame.present_unfulfilled", new
            {
                window = SurfaceAmbient.IdOf(form),
                intent,
                model = SurfacePresentModelText.Of(composed),
                sinceMountMs,
                chain,
                presentRequests = SurfacePresentHost.PresentCounterText.Of(present, x => x.PresentRequests),
                composedPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.ComposedPresents),
                emptyPresents = SurfacePresentHost.PresentCounterText.Of(present, x => x.EmptyPresents),
                composedDeliveries = SurfacePresentHost.PresentCounterText.Of(deliveriesAfter),
                watchDrives = SurfacePresentHost.PresentCounterText.Of(watchDrives),
                // 本行是**证据引用**，不是第二判决：判决由状态机唯一给出，此处只指向它（同一 verdict 不出现两个求值点）。
                judgedBy = "surface-present-ready-timeout",
                claimScope = "evidence",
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
