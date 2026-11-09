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
    /// 带进度与截止的调用（默认为旧方法转发 ⇒ 存量测试替身零改；真实 client 覆写）。
    /// <para><paramref name="deadlineUtc"/> 为绝对截止；<paramref name="progress"/> 为进度出口。</para>
    /// </summary>
    Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        IProgress<McpProgress>? progress,
        DateTimeOffset? deadlineUtc,
        CancellationToken ct = default)
        => CallToolAsync(toolName, argumentsJson, ct);
}
