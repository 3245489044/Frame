namespace UniversalWorkflowFramework.Presence;

/// <summary>
/// 存在性出口文案单点：业务面禁自拼「目标不存在」等文案（同句折叠正是本框架要消除的）。
/// </summary>
public static class PresenceOutcomeText
{
    /// <summary>状态标签。</summary>
    /// <param name="state">四态。</param>
    public static string Label(PresenceState state) => state switch
    {
        PresenceState.Present => "存在",
        PresenceState.Absent => "不存在",
        PresenceState.Undecidable => "不可判定",
        PresenceState.Unsupported => "能力未装配",
        _ => "不可判定",
    };

    /// <summary>完整出口文案（Subject + 状态 + 原因码）。</summary>
    /// <param name="subject">被判定对象。</param>
    /// <param name="state">四态。</param>
    /// <param name="reasonCode">原因码。</param>
    public static string Describe(string subject, PresenceState state, string? reasonCode)
    {
        var label = Label(state);
        return reasonCode is { Length: > 0 }
            ? $"（{label}）{subject}；原因={reasonCode}"
            : $"（{label}）{subject}";
    }
}
