namespace CallCenter.LlmGate.Model;

/// <summary>
/// 入站请求的捕获事实（调用前可判的全部结构事实）。
/// <see cref="EstimatedCostUsd"/> 为字符估算，<see cref="PriceKnown"/> 表示模型是否有定价。
/// </summary>
public sealed record CallCapture(
    string CallId,
    string Endpoint,
    string Method,
    string? Model,
    bool Stream,
    int Hop,
    string ClientId,
    string? SessionId,
    string? TaskKey,
    string? RoundId,
    string? Caller,
    int MessageCount,
    string RoleHistogram,
    int SystemChars,
    int UserChars,
    int HistoryChars,
    int ToolCount,
    string? ToolNamesHash,
    int RequestBytes,
    string RequestFingerprint,
    string RequestBody,
    int TotalChars,
    decimal? EstimatedCostUsd,
    bool PriceKnown,
    string? RunId = null,
    string? IdentitySource = null,
    string? ApiId = null,
    string? LogicalRoute = null,
    string? RouteSource = null,
    int Attempt = 1,
    string? FallbackFromApiId = null,
    string? KeyId = null,
    string? ModelUpstream = null,
    string? CallKind = null,
    int? MaxInputCharsPerCall = null,
    long? MaxRunTokens = null,
    decimal? MaxRunCostUsd = null,
    decimal? HoldCostUsd = null,
    int? HoldTimeoutMs = null,
    bool? HoldUnknownModel = null,
    string? HoldMode = null)
{
    /// <summary>归属缺失（会话/任务/运行三者都未提供）。</summary>
    public bool IsAttributionMissing
        => string.IsNullOrWhiteSpace(SessionId) && string.IsNullOrWhiteSpace(TaskKey) && string.IsNullOrWhiteSpace(RunId);

    /// <summary>是否存在显式 use 身份（taskKey/runId/sessionId 任一）。</summary>
    public bool HasUseIdentity
        => !string.IsNullOrWhiteSpace(TaskKey) || !string.IsNullOrWhiteSpace(RunId) || !string.IsNullOrWhiteSpace(SessionId);

    /// <summary>显式 use 身份键：taskKey &gt; runId &gt; sessionId；缺失返回 null。</summary>
    public string? ExplicitUseKey
        => !string.IsNullOrWhiteSpace(TaskKey) ? TaskKey!
            : !string.IsNullOrWhiteSpace(RunId) ? RunId!
            : !string.IsNullOrWhiteSpace(SessionId) ? SessionId! : null;

    /// <summary>一次使用（use）维度键：显式身份优先，最后兜底 clientId（严格模式下由规则拒绝）。</summary>
    public string UseKeyResolved => ExplicitUseKey ?? ClientId;

    /// <summary>会话维度键（缺失退化到 ClientId，不隐藏）。</summary>
    public string SessionKey => string.IsNullOrWhiteSpace(SessionId) ? ClientId : SessionId!;

    /// <summary>兼容旧调用点：等价于 <see cref="UseKeyResolved"/>。</summary>
    public string TaskKeyResolved => UseKeyResolved;

    /// <summary>身份来源：taskKey（旧 X-Llm-Task）/ header（X-Agent-*）/ runId / sessionId / clientId-fallback。</summary>
    public string EffectiveIdentitySource => !string.IsNullOrWhiteSpace(IdentitySource)
        ? IdentitySource!
        : !string.IsNullOrWhiteSpace(TaskKey) ? "taskKey"
        : !string.IsNullOrWhiteSpace(RunId) ? "runId"
        : !string.IsNullOrWhiteSpace(SessionId) ? "sessionId" : "clientId-fallback";

    /// <summary>按优先级解析一次使用键：taskKey → runId → sessionId → clientId。</summary>
    public static string ResolveUseKey(string? taskKey, string? runId, string? sessionId, string clientId)
        => !string.IsNullOrWhiteSpace(taskKey) ? taskKey!
            : !string.IsNullOrWhiteSpace(runId) ? runId!
            : !string.IsNullOrWhiteSpace(sessionId) ? sessionId! : clientId;

    /// <summary>兼容旧签名：等价于 <see cref="ResolveUseKey(string?, string?, string?, string)"/>（无 runId）。</summary>
    public static string ResolveTaskKey(string? taskKey, string? sessionId, string clientId)
        => ResolveUseKey(taskKey, null, sessionId, clientId);
}
