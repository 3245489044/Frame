#nullable enable

using System;
using ContractFramework.Observability;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 一拍帧账（G4）：本拍全部证据行的**唯一**数据源。
/// <para>为什么需要它：<c>frame.pipeline.timing</c> / <c>frame.pipeline.health</c> / <c>frame.pipeline.capture.wait</c>
/// 过去各自在发射处重新判定「本拍有没有帧」「某段有没有跑」「计数要不要出」，于是同一拍在不同出口
/// 得到不同的空值策略（最典型：<c>frame=absent</c> 时 <c>captureMarshals</c> 仍输出累计值）。
/// 现在「本拍是否有帧」只由 <see cref="FrameIdentity"/> 绑定一次，计数类字段一律经
/// <see cref="FrameScoped(long)"/> 出口：无帧 ⇒ 占位词（<c>AX.NoSilentOutlet</c> 的 U 出口），
/// 有帧 ⇒ 数值（0 是合法值）。</para>
/// <para>crit:micro —— 本对象只承载观测事实，不作为「帧可用/渲染正确」的放行依据。</para>
/// </summary>
internal readonly record struct FrameBeatReport(
    FrameIdentity Identity,
    string Outcome,
    bool Produced,
    bool Delivered,
    string Trigger,
    double CycleMs,
    bool Rendered,
    bool ComposeRan,
    bool GatherLate,
    double? GatherMs,
    double? ComposeMs,
    double? EmitMs,
    double? DeliverMs,
    int? Cards,
    double? GatherOverrunMs,
    string Fingerprint,
    string Failure,
    string FailureDetail,
    int? CapturedCards,
    long EmptySuppressed)
{
    /// <summary>本拍是否成立了一帧（唯一判据 = 帧身份，不读渲染器其它字段）。</summary>
    public bool HasFrame => Identity.Frame is not null;

    /// <summary>计数类字段唯一出口：无帧 ⇒ 占位词；有帧 ⇒ 数值。</summary>
    public object FrameScoped(long value) => HasFrame ? (object)value : UnknownTokens.Dash;

    /// <summary>可空计数类字段唯一出口：无帧或无值 ⇒ 占位词。</summary>
    public object FrameScoped(long? value)
        => HasFrame && value is { } known ? (object)known : UnknownTokens.Dash;

    /// <summary>测量类字段唯一出口：本拍未执行 ⇒ 占位词（不得以上一拍残留值冒充本拍测量）。</summary>
    public object Milliseconds(double? value)
        => HasFrame && value is { } known ? (object)Math.Round(known, 2) : UnknownTokens.Dash;

    /// <summary>整型卡数投影（<see cref="Cards"/> 是渲染器口径 <c>int?</c>）。</summary>
    public object CardCount() => FrameScoped(Cards is { } cards ? (long?)cards : null);

    /// <summary>采集卡数投影（本拍采集通道写入；无采集 ⇒ 占位词）。</summary>
    public object CapturedCardCount() => FrameScoped(CapturedCards is { } cards ? (long?)cards : null);

    /// <summary>
    /// 拍起点唯一构造：所有输入必须在**本拍边界**取好（不得在发射器里再读渲染器可变字段）。
    /// </summary>
    public static FrameBeatReport Create(
        FrameIdentity identity,
        string outcome,
        bool delivered,
        string trigger,
        double cycleMs,
        bool rendered,
        bool composeRan,
        bool gatherLate,
        double? gatherMs,
        double? composeMs,
        double? emitMs,
        double? deliverMs,
        int? cards,
        double? gatherOverrunMs,
        string fingerprint,
        string failure,
        string failureDetail,
        int? capturedCards,
        long emptySuppressed)
        => new(
            identity, outcome, identity.Produced, delivered, trigger, cycleMs, rendered, composeRan, gatherLate,
            gatherMs, composeMs, emitMs, deliverMs, cards, gatherOverrunMs, fingerprint, failure, failureDetail,
            capturedCards, emptySuppressed);
}
