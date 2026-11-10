using System.Text.Json;
using System.Text.Json.Nodes;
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
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private McpClient? _client;
    private bool _connected;
    private bool _disposed;

    private CallCenterHttpMcpClient(Uri endpoint) => _endpoint = endpoint;

    /// <summary>是否已建立 MCP 会话。</summary>
    public bool IsConnected => _connected;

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
        var tools = new List<McpToolInfo>();
        foreach (var t in await mcp.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false))
            tools.Add(new McpToolInfo(t.Name, t.Description, default));
        return tools;
    }

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(string toolName, string? argumentsJson, CancellationToken ct = default)
        => CallToolCoreAsync(toolName, argumentsJson, progress: null, deadlineUtc: null, meta: null, ct);

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        IProgress<McpProgress>? progress,
        DateTimeOffset? deadlineUtc,
        CancellationToken ct = default)
        => CallToolCoreAsync(toolName, argumentsJson, progress, deadlineUtc, meta: null, ct);

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        McpCallContext? context,
        CancellationToken ct = default)
        => CallToolCoreAsync(
            toolName, argumentsJson, context?.Progress, context?.DeadlineUtc,
            McpProtocol.ToMetaObject(context?.Meta), ct);

    private async Task<McpCallResponse> CallToolCoreAsync(
        string toolName,
        string? argumentsJson,
        IProgress<McpProgress>? progress,
        DateTimeOffset? deadlineUtc,
        JsonObject? meta,
        CancellationToken ct)
    {
        var mcp = await EnsureConnectedAsync(ct).ConfigureAwait(false);

        // 截止单源：只消费宿主给定 deadline（不再自造 60s 常量）；无截止则仅随调用方令牌。
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (deadlineUtc is { } deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
                throw new OperationCanceledException(
                    $"deadline-exceeded:{toolName}", cts.Token);
            cts.CancelAfter(remaining);
        }

        var sdkProgress = ToSdkProgress(progress, toolName);
        var options = meta is null ? null : new RequestOptions { Meta = meta };
        ModelContextProtocol.Protocol.CallToolResult response;
        try
        {
            response = await mcp.CallToolAsync(
                    toolName,
                    McpProtocol.ParseArguments(argumentsJson),
                    sdkProgress,
                    options,
                    cts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && cts.IsCancellationRequested)
        {
            // 宿主截止到点（非调用方主动取消）：可见化后原样抛出，禁降级为普通失败。
            McpProtocolTrace.CancelDelivered();
            throw;
        }

        var text = McpProtocol.ExtractText(response.Content);
        var (view, structured, fellBack) = McpProtocol.ExtractStructured(text, response.StructuredContent);
        if (fellBack && !string.IsNullOrWhiteSpace(view))
            McpProtocolTrace.StructuredFallback(toolName);

        return response.IsError == true
            ? McpCallResponse.Fail(string.IsNullOrWhiteSpace(view) ? $"调用 '{toolName}' 失败（MCP isError）" : view, structured)
            : McpCallResponse.Ok(string.IsNullOrWhiteSpace(view) ? "null" : view, structured);
    }

    /// <summary>平台进度出口 → SDK 进度通知（值为证据，不参与业务判定）；每帧计入 <c>McpProgressForwarded</c>。</summary>
    internal static IProgress<ModelContextProtocol.ProgressNotificationValue>? ToSdkProgress(
        IProgress<McpProgress>? progress, string toolName)
        => progress is null
            ? null
            : new Progress<ModelContextProtocol.ProgressNotificationValue>(p =>
            {
                McpProtocolTrace.ProgressForwarded();
                progress.Report(new McpProgress(
                    Stage: p.Message ?? "progress",
                    Percent: p.Total is { } total and > 0 ? (int)(p.Progress / total * 100) : null,
                    Detail: p.Message));
            });

    private async Task<McpClient> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_connected && _client is not null)
            return _client;

        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_connected && _client is not null)
                return _client;

            ThrowIfDisposed();
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = _endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
            });
            _client = await McpClient.CreateAsync(transport, new McpClientOptions(), cancellationToken: ct).ConfigureAwait(false);
            _connected = true;
            return _client;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    /// <summary>
    /// 与具体端点 / 传输无关的入参解析与 content 提取已收敛至 <see cref="McpProtocol"/>（SingleImplementation / TH-12）。
    /// </summary>
    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(CallCenterHttpMcpClient));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _connected = false;

        var c = _client;
        _client = null;
        if (c is not null)
        {
            try
            {
                await c.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 释放会话尽力而为，不抛。
            }
        }

        _connectGate.Dispose();
    }
}
