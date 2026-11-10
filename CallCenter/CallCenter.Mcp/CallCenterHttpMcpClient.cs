using CallCenter.Core.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace CallCenter.Mcp;

/// <summary>
/// 到 CallCenter 本机 HTTP MCP server 承载的 Loopback client（Streamable HTTP）。用官方 SDK
/// <see cref="HttpClientTransport"/> 连 <c>http://localhost:{port}/mcp</c>，与外部 Cline/Claude 同一端点。
/// 实现 <see cref="IMcpToolClient"/>（stdio <see cref="McpClientConnection"/> 的 HTTP 姊妹，SingleImplementation/TH-12）。
/// Agent/FileDriven 经此回连 CallCenter 承载调用工具，不再自持 HTTP server。调用方持有生命周期（DisposeAsync）。
/// </summary>
public sealed class CallCenterHttpMcpClient : IMcpToolClient
{
    /// <summary>缺省本机承载端口（Host --http 未指定 --port 时由承载预留空闲端口，client 缺省连本端口；测试可覆盖）。</summary>
    public const int DefaultMcpPort = 3201;

    private readonly Uri _endpoint;
    private readonly McpClientLifetime<McpClient> _lifetime = new();

    private CallCenterHttpMcpClient(Uri endpoint) => _endpoint = endpoint;

    /// <summary>是否已建立 MCP 会话。</summary>
    public bool IsConnected => _lifetime.IsConnected;

    /// <summary>以指定端点连接（endpoint 缺省 localhost:DefaultMcpPort/mcp）。</summary>
    public static async Task<CallCenterHttpMcpClient> ConnectAsync(
        Uri? endpoint = null, int? port = null, string path = "/mcp", CancellationToken ct = default)
    {
        var uri = endpoint ?? new Uri($"http://localhost:{port ?? DefaultMcpPort}{path}");
        var client = new CallCenterHttpMcpClient(uri);
        await client.EnsureConnectedAsync(ct).ConfigureAwait(false);
        return client;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        var mcp = await EnsureConnectedAsync(ct).ConfigureAwait(false);
        // 投影单源（DUP-11/ERR-15）：schema 经 McpProtocol 保留，禁在本类自建 McpToolInfo。
        return McpProtocol.ToToolInfos(
            (await mcp.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false)).Select(t => t.ProtocolTool));
    }

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(string toolName, string? argumentsJson, CancellationToken ct = default)
        => CallToolAsync(toolName, argumentsJson, context: null, ct);

    /// <inheritdoc />
    public async Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        McpCallContext? context,
        CancellationToken ct = default)
    {
        var mcp = await EnsureConnectedAsync(ct).ConfigureAwait(false);
        return await McpProtocol.ExecuteCallAsync(
            toolName, argumentsJson, context,
            (args, sdkProgress, options, token) => mcp.CallToolAsync(toolName, args, sdkProgress, options, token),
            ct).ConfigureAwait(false);
    }

    /// <summary>懒连接（幂等；并发只建一个会话）—— 单门闩在 <see cref="McpClientLifetime{T}"/>（DUP-12/DUP-16）。</summary>
    private Task<McpClient> EnsureConnectedAsync(CancellationToken ct)
        => _lifetime.EnsureAsync(
            async token =>
            {
                var transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = _endpoint,
                    TransportMode = HttpTransportMode.StreamableHttp,
                });
                return await McpClient.CreateAsync(transport, new McpClientOptions(), cancellationToken: token)
                    .ConfigureAwait(false);
            },
            ct);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _lifetime.DisposeAsync();
}
