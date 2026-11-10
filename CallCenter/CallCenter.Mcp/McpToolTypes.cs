using System.Text.Json;

namespace CallCenter.Mcp;

/// <summary>MCP 端点侧工具元数据（语言无关，供投影为 CallCenter 数据面工具描述符）。</summary>
public sealed record McpToolInfo(
    string Name,
    string? Description,
    JsonElement? InputSchema);

/// <summary>MCP 进度（平台层中性值；由 MCP 进度通知映射而来）。</summary>
/// <param name="Stage">阶段名。</param>
/// <param name="Percent">百分比（可空 = 未知）。</param>
/// <param name="Detail">明细（可空）。</param>
public sealed record McpProgress(string Stage, int? Percent = null, string? Detail = null);

/// <summary>
/// 一次调用的宿主侧约束（中性值）：进度出口 + 绝对截止 + <c>_meta</c> 宿主注入口袋。
/// <para>
/// 纪律：<see cref="Meta"/> 只承载宿主注入的调用约束（截止/身份），**不进工具 schema**；
/// 模型可见参数面保持不变（INV-2）。
/// </para>
/// </summary>
/// <param name="Progress">进度出口（可空 = 不透传）。</param>
/// <param name="DeadlineUtc">本调用绝对截止（可空 = 继承）。</param>
/// <param name="Meta">随请求 <c>_meta</c> 下发的宿主键值（可空）。</param>
public sealed record McpCallContext(
    IProgress<McpProgress>? Progress = null,
    DateTimeOffset? DeadlineUtc = null,
    IReadOnlyDictionary<string, string?>? Meta = null);

/// <summary>
/// 调用信封里随 <c>_meta</c> 传递的宿主注入约束（服务端读取面）。
/// 缺失项一律 <c>null</c>（= 继承 / 未知），禁伪造缺省值。
/// </summary>
/// <param name="CallId">调用键（宿主注入）。</param>
/// <param name="RunId">所属 run。</param>
/// <param name="Round">所属轮（null = 未注入；禁以 0 冒充"第 0 轮"）。</param>
/// <param name="TaskKey">任务键。</param>
/// <param name="HistoryId">历史容器键。</param>
/// <param name="WorkflowId">工作流端点命名空间。</param>
/// <param name="DeadlineUtc">绝对截止。</param>
public sealed record McpCallMeta(
    string? CallId = null,
    string? RunId = null,
    int? Round = null,
    string? TaskKey = null,
    string? HistoryId = null,
    string? WorkflowId = null,
    DateTimeOffset? DeadlineUtc = null)
{
    /// <summary>空约束（未注入）。</summary>
    public static McpCallMeta Empty { get; } = new();
}

/// <summary>
/// 一次 MCP 工具调用结果（统一返回，不绑定 SDK 具体类型）。
/// <para><see cref="StructuredJson"/> = 唯一结构化结果载体；<see cref="Text"/> 仅视图（禁二次解析当判据）。</para>
/// </summary>
public sealed record McpCallResponse(
    bool IsError,
    string? Text,
    string? StructuredJson = null)
{
    public static McpCallResponse Ok(string text, string? structuredJson = null) => new(false, text, structuredJson);

    public static McpCallResponse Fail(string text, string? structuredJson = null) => new(true, text, structuredJson);
}

/// <summary>
/// 到 MCP 端点的工具调用端口：由 <see cref="McpClientConnection"/> 用官方 ModelContextProtocol SDK 承载
/// stdio 连接，供单测以内存实现注入（不必拉起 node 进程）即可驱动 <see cref="McpBridgeTrack"/>。
/// </summary>
public interface IMcpToolClient : IAsyncDisposable
{
    Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(bool forceRefresh = false, CancellationToken ct = default);

    Task<McpCallResponse> CallToolAsync(string toolName, string? argumentsJson, CancellationToken ct = default);

    /// <summary>
    /// 带进度与截止的调用（默认转 context 入口 ⇒ 不丢约束；真实 client 不再各自覆写此重载）。
    /// <para><paramref name="deadlineUtc"/> 为绝对截止；<paramref name="progress"/> 为进度出口。</para>
    /// </summary>
    Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        IProgress<McpProgress>? progress,
        DateTimeOffset? deadlineUtc,
        CancellationToken ct = default)
        => CallToolAsync(toolName, argumentsJson, new McpCallContext(progress, deadlineUtc), ct);

    /// <summary>
    /// 带宿主约束（进度 + 截止 + <c>_meta</c>）的调用。默认转发旧重载 ⇒ 存量测试替身零改；
    /// 真实 client 覆写以把 <see cref="McpCallContext.Meta"/> 写进请求 <c>_meta</c>。
    /// </summary>
    Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        McpCallContext? context,
        CancellationToken ct = default)
        => CallToolAsync(toolName, argumentsJson, context?.Progress, context?.DeadlineUtc, ct);
}
