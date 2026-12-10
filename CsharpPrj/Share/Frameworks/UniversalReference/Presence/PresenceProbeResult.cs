using System.Collections.Generic;

namespace UniversalWorkflowFramework.Presence;

/// <summary>
/// 只读探针结果（结构事实）：<see cref="Evidence"/> 只放读面 id / 提交序号 / 载体名，
/// 禁放动机、必要性、收益等叙述（判据载体合规）。
/// </summary>
/// <param name="Subject">被探测对象（键或实体引用）。</param>
/// <param name="State">四态结论。</param>
/// <param name="ReasonCode">原因码（非 <see cref="PresenceState.Present"/> 时给出，受控词见 <see cref="PresenceReasonCodes"/>）。</param>
/// <param name="Revision">行版本（不可读 ⇒ 0）。</param>
/// <param name="RevisionSupported">版本轴是否可用（内容事实；禁由 Revision&gt;0 反推）。</param>
/// <param name="Evidence">结构证据（可选，禁叙述）。</param>
public sealed record PresenceProbeResult(
    string Subject,
    PresenceState State,
    string? ReasonCode,
    long Revision,
    bool RevisionSupported,
    IReadOnlyList<string>? Evidence = null)
{
    /// <summary>已证实存在（唯一可据以继续的状态）。</summary>
    public bool IsPresent => State == PresenceState.Present;

    /// <summary>已证实存在。</summary>
    public static PresenceProbeResult Present(
        string subject, long revision = 0, bool revisionSupported = false, IReadOnlyList<string>? evidence = null)
        => new(subject, PresenceState.Present, null, revision, revisionSupported, evidence);

    /// <summary>已证实不存在（带 absent-confirmed 原因码）。</summary>
    public static PresenceProbeResult Absent(string subject, IReadOnlyList<string>? evidence = null)
        => new(subject, PresenceState.Absent, PresenceReasonCodes.AbsentConfirmed, 0, false, evidence);

    /// <summary>不可判定（读失败/未覆盖），原因码必填。</summary>
    public static PresenceProbeResult Undecidable(
        string subject, string reasonCode, IReadOnlyList<string>? evidence = null)
        => new(subject, PresenceState.Undecidable, reasonCode, 0, false, evidence);

    /// <summary>能力/端口缺失（装配缺陷）。</summary>
    public static PresenceProbeResult Unsupported(
        string subject, string reasonCode = PresenceReasonCodes.ProbeUnregistered, IReadOnlyList<string>? evidence = null)
        => new(subject, PresenceState.Unsupported, reasonCode, 0, false, evidence);
}
