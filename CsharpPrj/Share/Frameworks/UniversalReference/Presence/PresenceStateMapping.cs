using System;
using UniversalWorkflowFramework.Relations;

namespace UniversalWorkflowFramework.Presence;

/// <summary>
/// 存在性词表唯一映射点：实体面三态与 bool+原因码探针 → <see cref="PresenceState"/>。
/// <para>业务面禁各自 switch（第二处映射 ⇒ 折叠风险；门禁计数 <c>presence-map-*</c>）。</para>
/// </summary>
public static class PresenceStateMapping
{
    /// <summary>实体面取证结论 → 四态。</summary>
    /// <param name="outcome">实体面三态。</param>
    public static PresenceState FromEntityFace(EntityFaceQueryOutcome outcome) => outcome switch
    {
        EntityFaceQueryOutcome.Satisfied => PresenceState.Present,
        EntityFaceQueryOutcome.Unsatisfied => PresenceState.Absent,
        EntityFaceQueryOutcome.Undecidable => PresenceState.Undecidable,
        _ => PresenceState.Undecidable,
    };

    /// <summary>
    /// bool 探针 → 四态：只有「不存在且原因码不在 presence.* 前缀域」才算 <see cref="PresenceState.Absent"/>；
    /// 原因码落在 presence.* 域 = 不可判定/缺失，禁折叠。
    /// </summary>
    /// <param name="exists">探针的存在判定。</param>
    /// <param name="reasonCode">探针原因码。</param>
    public static PresenceState FromProbe(bool exists, string? reasonCode)
    {
        if (exists) return PresenceState.Present;
        if (reasonCode is { Length: > 0 } code && code.StartsWith(PresenceReasonCodes.Prefix, StringComparison.Ordinal))
        {
            return string.Equals(code, PresenceReasonCodes.ProbeUnregistered, StringComparison.Ordinal)
                   || string.Equals(code, PresenceReasonCodes.UnsupportedKind, StringComparison.Ordinal)
                ? PresenceState.Unsupported
                : PresenceState.Undecidable;
        }

        return PresenceState.Absent;
    }
}
