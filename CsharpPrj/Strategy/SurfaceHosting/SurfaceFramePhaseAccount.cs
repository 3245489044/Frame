#nullable enable

using System;
using System.Collections.Generic;
using Modules.Hardware.Scheduling;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 帧相位账的**唯一投影点**：九相位「跑了没有 / 为什么没跑」。
/// <para>为什么必须有它：帧泵只在合成真正进入引擎时才结账（<see cref="FrameReport"/>）。
/// 而「本拍无采集输入」的出口在聚拢之前就返回，九相位、合成、桥、段池整段**未执行**，
/// 于是账上「本拍什么都没做」与「本拍不存在」不可区分——卡在哪一段、为什么，读不出来。
/// 本类把「未执行」也按同一 schema 结账，出口因此自证。</para>
/// <para>不新增报告对象：行类型复用 <see cref="PhaseReport"/> / <see cref="FramePhaseStatus"/>，
/// 也不复制 <see cref="FrameReport"/>（泵跑过时直接投影其 <see cref="FrameReport.Phases"/>）。</para>
/// <para>唯一写点 = 中止出口 <see cref="NoteAborted"/> / 成功出口 <see cref="NotePumped"/>；
/// 唯一读点 = <see cref="Read"/>（低频出口）。写读都在同一刷新线程，锁只用于把「码 + 明细 + 来源」
/// 作为一个整体读出（避免读到半新半旧的组合），不存在竞争。</para>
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
    private static string? _abortCode;
    private static string? _abortDetail;

    /// <summary>
    /// 登记一次「上游中止，本拍未进入九相位」。
    /// <para>写点唯一：只允许「出口自己」登记（当前唯一调用点 = 渲染器 <c>input==null</c> 出口），
    /// 不得由观测方补写——否则中止点与真正返回点会分叉成两个。</para>
    /// </summary>
    /// <param name="code">受控判据码（例：<c>surface-capture-input-absent</c>）。</param>
    /// <param name="detail">结构化原因（键=值;…，禁自由文本）。</param>
    public static void NoteAborted(string code, string detail)
    {
        lock (Gate)
        {
            _abortCode = string.IsNullOrWhiteSpace(code) ? NotAccountedReason : code;
            _abortDetail = detail;
        }
    }

    /// <summary>泵真的结账了 ⇒ 清中止登记（中止只表达「最近一次中止」，不表达当前状态）。</summary>
    public static void NotePumped()
    {
        lock (Gate)
        {
            _abortCode = null;
            _abortDetail = null;
        }
    }

    /// <summary>
    /// 取本拍相位账。
    /// <para><paramref name="report"/> 必须由调用方保证是**本拍**的：读取方不得把上一拍的
    /// <see cref="FrameReport"/> 冒充本拍（那会让「本拍没跑」读成「本拍跑了」）。</para>
    /// </summary>
    /// <returns>
    /// <c>Source</c>：<see cref="SourcePump"/> / <see cref="SourceAborted"/> / <see cref="SourceNone"/>；
    /// <c>FrameIndex</c>：泵结账代次（非泵来源 = -1）；
    /// <c>Abort</c>：中止码+明细（无中止 = "-"）；
    /// <c>WithinBudget</c>：泵的预算判据（非泵来源 = null，不冒充「在预算内」）；
    /// <c>Rows</c>：九行，恒为九行。
    /// </returns>
    public static (string Source, long FrameIndex, string Abort, bool? WithinBudget, IReadOnlyList<PhaseReport> Rows)
        Read(FrameReport? report)
    {
        if (report is not null && report.Phases.Count > 0)
            return (SourcePump, report.FrameIndex, "-", report.WithinBudget, report.Phases);

        string? registered;
        string? detail;
        lock (Gate)
        {
            registered = _abortCode;
            detail = _abortDetail;
        }

        var code = registered ?? NotAccountedReason;
        var reason = UpstreamPrefix + (string.IsNullOrEmpty(detail) ? code : code + "(" + detail + ")");
        var rows = new PhaseReport[PhaseOrder.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            // 未执行 ≠ 超界：额度/条目/耗时都留 0，Over 因此恒 false（不制造「超支」假事实）。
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

        var source = registered is null ? SourceNone : SourceAborted;
        return (source, -1, string.IsNullOrEmpty(detail) ? code : code + "(" + detail + ")", null, rows);
    }
}
