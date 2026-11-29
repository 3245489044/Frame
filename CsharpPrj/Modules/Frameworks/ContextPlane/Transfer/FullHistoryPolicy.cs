namespace Modules.Frameworks.ContextPlane;

/// <summary>
/// 全量历史传递模式（默认拒绝）：`allow_full_history=true` 必须同时持票据，否则拒绝。
/// <para>默认值 <see cref="AllowFullHistoryDefault"/>=false 是结构事实；票据为空 ⇒ <see cref="UnauthorizedCode"/>。</para>
/// </summary>
public static class FullHistoryPolicy
{
    /// <summary>默认关闭（唯一常量；禁各处另写 false）。</summary>
    public const bool AllowFullHistoryDefault = false;

    /// <summary>拒绝码（唯一常量）。</summary>
    public const string UnauthorizedCode = "full-history-unauthorized";

    public static bool IsAuthorized(bool allowFullHistory, string? ticket)
        => allowFullHistory && !string.IsNullOrWhiteSpace(ticket);

    public static string Check(bool allowFullHistory, string? ticket)
        => !allowFullHistory || IsAuthorized(allowFullHistory, ticket) ? string.Empty : UnauthorizedCode;
}
