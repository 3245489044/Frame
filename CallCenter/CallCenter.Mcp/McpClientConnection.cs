using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace CallCenter.Mcp;

/// <summary>
/// 到 MCPBridge（Node stdio MCP server）的自包含客户端：用官方 ModelContextProtocol SDK 的 <see cref="McpClient"/>
/// 承载「spawn node + stdio + JSON-RPC」，技术路径与 Agent 侧 <see cref="McpBridgeClient"/> 同源（SingleImplementation，
/// 不复刻自研 JSON-RPC 读循环）。本实现不引用 Agent 工程，使 CallCenter 独立接入 Node MCPBridge（TS/PS 轨）。
/// 调用方持有生命周期（连接后经 <see cref="DisposeAsync"/> 释放 node 进程）。
/// </summary>
public sealed class McpClientConnection : IMcpToolClient
{
    private const string DefaultNodePath = "node";

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly string _nodePath;
    private readonly string _bridgeScriptPath;
    private readonly string _workingDirectory;

    private McpClient? _client;
    private bool _disposed;
    private bool _connected;
    private McpToolInfo[]? _cachedTools;
    private DateTime _cacheTimestamp;

    /// <summary>是否已建立 MCP 会话。</summary>
    public bool IsConnected => _connected;

    private McpClientConnection(string nodePath, string bridgeScriptPath, string workingDirectory)
    {
        _nodePath = nodePath;
        _bridgeScriptPath = bridgeScriptPath;
        _workingDirectory = workingDirectory;
    }

    /// <summary>
    /// 建立连接：以 <c>node &lt;bridgeScript&gt;</c> 起 stdio MCP 会话。入口脚本（MCPBridge build/index.js）不存在则抛
    /// <see cref="FileNotFoundException"/>（提示先构建 MCPBridge）。调用方负责在结束时 <see cref="DisposeAsync"/>。
    /// </summary>
    public static async Task<McpClientConnection> ConnectAsync(
        string bridgeScriptPath,
        string? nodePath = null,
        CancellationToken ct = default)
    {
        var full = Path.GetFullPath(bridgeScriptPath);
        if (!File.Exists(full))
            throw new FileNotFoundException(
                $"MCPBridge 入口脚本未找到: {full}。请先构建 MCPBridge 项目（node build 产出 build/index.js）。", full);

        var connection = new McpClientConnection(
            nodePath ?? DefaultNodePath,
            full,
            Path.GetDirectoryName(full) ?? Path.GetFullPath("."));
        await connection.ConnectCoreAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        EnsureConnected();
        if (!forceRefresh && _cachedTools != null && DateTime.UtcNow - _cacheTimestamp < CacheTtl)
            return _cachedTools;

        var tools = new List<McpToolInfo>();
        foreach (var t in await _client!.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false))
            tools.Add(new McpToolInfo(t.Name, t.Description, default));

        _cachedTools = tools.ToArray();
        _cacheTimestamp = DateTime.UtcNow;
        return _cachedTools;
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
        EnsureConnected();

        // 截止单源：只消费宿主给定 deadline（不再自造 60s 常量）。
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (deadlineUtc is { } deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
                throw new OperationCanceledException($"deadline-exceeded:{toolName}", cts.Token);
            cts.CancelAfter(remaining);
        }

        var args = McpProtocol.ParseArguments(argumentsJson);
        var options = meta is null ? null : new RequestOptions { Meta = meta };
        ModelContextProtocol.Protocol.CallToolResult response;
        try
        {
            response = await _client!.CallToolAsync(
                    toolName, args, CallCenterHttpMcpClient.ToSdkProgress(progress, toolName), options, cts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && cts.IsCancellationRequested)
        {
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

    /// <summary>
    /// 与具体端点 / 传输无关的入参解析与 content 提取已收敛至 <see cref="McpProtocol"/>（SingleImplementation / TH-12）。
    /// </summary>
    private async Task ConnectCoreAsync(CancellationToken ct)
    {
        if (_connected)
            return;

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = _nodePath,
            Arguments = new[] { _bridgeScriptPath },
            WorkingDirectory = _workingDirectory,
        });

        _client = await McpClient.CreateAsync(transport, new McpClientOptions(), cancellationToken: ct).ConfigureAwait(false);
        _connected = true;
    }

    private void EnsureConnected()
    {
        if (!_connected || _client == null)
            throw new InvalidOperationException("MCPBridge 未连接。请先调用 ConnectAsync()。");
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _connected = false;
        _cachedTools = null;

        if (_client != null)
        {
            try
            {
                await _client.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 释放进程尽力而为，不抛。
            }

            _client = null;
        }
    }
}
