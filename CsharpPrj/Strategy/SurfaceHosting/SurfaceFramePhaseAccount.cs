#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.FrameLink.Beat;
using Modules.Hardware.Scheduling;
using Share.SurfacePaint.Engine;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 帧相位账的**唯一投影点**：九相位「跑了没有 / 为什么没跑」。
/// <para>为什么必须有它：帧泵只在合成真正进入引擎时才结账（<see cref="FrameReport"/>）。
/// 而「本拍无采集输入」的出口在聚拢之前就返回，九相位、合成、桥、段池整段**未执行**，
/// 于是账上「本拍什么都没做」与「本拍不存在」不可区分——卡在哪一段、为什么，读不出来。
/// 本类把「未执行」也按同一 schema 结账，出口因此自证。</para>
/// <para>不新增报告对象：行类型复用 <see cref="PhaseReport"/> / <see cref="FramePhaseStatus"/>，
/// 也不复制 <see cref="FrameReport"/>（泵跑过时直接投影其 <see cref="FrameReport.Phases"/>）。</para>
/// <para><b>三处出口同一笔账</b>：泵结账、合成中止都写进按拍交接账（<see cref="FrameBeatAccounts"/>），
/// 本类只做投影：本拍被中止 ⇒ <see cref="SourceAborted"/> + 中止码（含开销量）；
/// 本拍结过账 ⇒ <see cref="SourcePump"/> + **本拍聚合**（一次合成的多次引擎往返求和，不是最后一张卡）；
/// 两者都没有 ⇒ 再看 <see cref="Aborts"/> 的入口中止登记（合成根本没进入）⇒ 仍无 ⇒ <see cref="SourceNone"/>。</para>
/// <para><b>泵报告的所有权 = 这一拍</b>：报告不是本类的状态，而是由调用方按拍传入
/// （<c>SurfaceEngineFramePump.LastFrameReport</c> 投影自按拍交接账 <c>FrameBeatAccounts.Current</c>）。
/// 合成在车道线程结账、本类在刷新线程读取，因此**不得**改成线程静态字段——那会让读者恒读到 null，
/// 把「泵跑过」渲染成 <see cref="SourceNone"/>。中止登记按**窗口键**分槽（见 <see cref="Aborts"/>），
/// 入口出口同线程、同一窗口键读写。</para>
/// </summary>
public static class SurfaceFramePhaseAccount
{
    /// <summary>九相位固定序（顺序由枚举声明保证，与帧泵同源；此处不复写顺序表）。</summary>
    private static readonly FramePhase[] PhaseOrder = (FramePhase[])Enum.GetValues(typeof(FramePhase));

    /// <summary>未执行行的原因前缀：上游没把本拍推进到九相位。</summary>
    public const string UpstreamPrefix = "upstream:";

    /// <summary>「连中止账都没有」的原因码（既不合成、也没有登记）。</summary>
    public const string NotAccountedReason = "not-accounted";

    /// <summary>来源：泵真的结了账（相位来自真实测量）。</summary>
    public const string SourcePump = "pump";

    /// <summary>来源：上游中止，九相位整段未执行（相位来自中止登记）。</summary>
    public const string SourceAborted = "aborted";

    /// <summary>来源：既没结账也没中止登记（观测缺口本身也是一条事实）。</summary>
    public const string SourceNone = "none";

    private static readonly object Gate = new();

    /// <summary>
    /// 中止登记按**窗口键**分槽（键 = 渲染器 <c>SlotKey</c>，形如 <c>surface:&lt;windowId&gt;</c>）。
    /// <para>为什么必须带键：本类是静态单槽，多窗口并发合成时 A 的出口会改写 B 的中止事实，
    /// 而 B 的读取口再把 A 的账读成自己的——「本拍没结账」于是被别的窗口冒充。</para>
    /// <para>生命周期 = 窗口生命周期：窗口销毁时由宿主 <c>Forget</c>，不留跨窗残留。</para>
    /// </summary>
    private static readonly Dictionary<string, (string Code, string Detail)> Aborts = new(StringComparer.Ordinal);

    /// <summary>
    /// 登记一次「上游中止，本拍未进入九相位」。
    /// <para>写点唯一：只允许「出口自己」登记（当前唯一调用点 = 渲染器 <c>input==null</c> 出口），
    /// 不得由观测方补写——否则中止点与真正返回点会分叉成两个。</para>
    /// </summary>
    /// <param name="windowKey">窗口键（同一窗口的登记与读取必须用同一个键）。</param>
    /// <param name="code">受控判据码（例：<c>surface-capture-input-absent</c>）。</param>
    /// <param name="detail">结构化原因（键=值;…，禁自由文本）。</param>
    public static void NoteAborted(string windowKey, string code, string detail)
    {
        lock (Gate)
        {
            Aborts[windowKey] = (
                string.IsNullOrWhiteSpace(code) ? NotAccountedReason : code,
                detail);
        }
    }

    /// <summary>泵真的结账了 ⇒ 清该窗口的中止登记（中止只表达「最近一次中止」，不表达当前状态）。</summary>
    public static void NotePumped(string windowKey)
    {
        lock (Gate)
        {
            Aborts.Remove(windowKey);
        }
    }

    /// <summary>窗口销毁：丢弃该键的中止登记（账本生命周期 = 窗口生命周期）。</summary>
    public static void Forget(string windowKey)
    {
        lock (Gate)
        {
            Aborts.Remove(windowKey);
        }
    }

    /// <summary>
    /// 取本拍相位账。
    /// <para><paramref name="report"/> 必须由调用方保证是**本拍**的（按拍交接账在每拍开账时换新，
    /// 因此「上一拍的报告」不会被交付到本拍）。读取方不得把上一拍的 <see cref="FrameReport"/>
    /// 冒充本拍（那会让「本拍没跑」读成「本拍跑了」）。</para>
    /// <para><see cref="SourceNone"/> 的唯一语义 = **本拍真的没有结账**（未进入合成 / 输入等价跳过 / 纯 CPU）。</para>
    /// </summary>
    /// <returns>
    /// <c>Source</c>：<see cref="SourcePump"/> / <see cref="SourceAborted"/> / <see cref="SourceNone"/>；
    /// <c>FrameIndex</c>：泵结账代次（非泵来源 = -1）；
    /// <c>Abort</c>：中止码+明细（无中止 = "-"）；
    /// <c>WithinBudget</c>：泵的预算判据（非泵来源 = null，不冒充「在预算内」）；
    /// <c>Rows</c>：九行，恒为九行。
    /// </returns>
    public static (string Source, long FrameIndex, string Abort, bool? WithinBudget, IReadOnlyList<PhaseReport> Rows)
        Read(string windowKey, FrameReport? report)
    {
        // 本拍的账（按拍交接，不是线程静态）：合成在中止出口登记一次，这里从同一笔账投影
        // ——「放弃」因此不再在 timing/health/phases 三处各写一套（此前放弃拍不入账，
        // phases 读成 not-accounted、而紧挨着的 abandoned 行写着真实开销量，自相矛盾）。
        var beat = FrameBeatAccounts.Current;
        var abandoned = beat.ConsumeAbandon();
        var snapshot = beat.Capture();

        if (abandoned is { } abandon)
        {
            var abort = string.IsNullOrEmpty(abandon.Detail)
                ? abandon.Code
                : abandon.Code + "(" + abandon.Detail + ")";

            // 已跑过若干子拍才被中止：行是真实测量（部分完成），来源仍如实写成 aborted。
            // 一行都没跑：九行 NotRun + 中止码，快速判据留 null（不冒充「在预算内」）。
            return snapshot.SubBeats > 0
                ? (SourceAborted, snapshot.FrameIndex, abort, snapshot.WithinBudget, snapshot.Rows)
                : (SourceAborted, -1, abort, null, NotRun(UpstreamPrefix + abort));
        }

        if (report is not null && report.Phases.Count > 0)
        {
            // 一次合成会多次往返引擎（逐卡 / 整批）：投影**本拍聚合**，不是「最后一张卡那一拍」。
            // 单子拍时快照与报告逐行一致，因此不必分叉。
            return snapshot.SubBeats > 0
                ? (SourcePump, snapshot.FrameIndex, "-", snapshot.WithinBudget, snapshot.Rows)
                : (SourcePump, report.FrameIndex, "-", report.WithinBudget, report.Phases);
        }

        string? registered = null;
        string? detail = null;
        lock (Gate)
        {
            if (Aborts.TryGetValue(windowKey, out var entry))
            {
                registered = entry.Code;
                detail = entry.Detail;
            }
        }

        var code = registered ?? NotAccountedReason;
        var reason = UpstreamPrefix + (string.IsNullOrEmpty(detail) ? code : code + "(" + detail + ")");
        var source = registered is null ? SourceNone : SourceAborted;
        return (source, -1, string.IsNullOrEmpty(detail) ? code : code + "(" + detail + ")", null, NotRun(reason));
    }

    /// <summary>九行「未执行」：未执行 ≠ 超界，额度/条目/耗时都留 0，<c>Over</c> 因此恒 false（不制造「超支」假事实）。</summary>
    private static PhaseReport[] NotRun(string reason)
    {
        var rows = new PhaseReport[PhaseOrder.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = new PhaseReport(
                Phase: PhaseOrder[i],
                Items: 0,
                ElapsedMs: 0d,
                QuotaItems: 0,
                QuotaMs: 0d,
                DeclaredLane: string.Empty,
                Status: FramePhaseStatus.NotRun,
                DegradeReason: reason);
        }

        return rows;
    }
}
