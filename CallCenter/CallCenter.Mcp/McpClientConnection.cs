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
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly string _nodePath;
    private readonly string _bridgeScriptPath;
    private readonly string _workingDirectory;
    private readonly McpClientLifetime<McpClient> _lifetime = new();

    private McpToolInfo[]? _cachedTools;
    private DateTime _cacheTimestamp;

    /// <summary>是否已建立 MCP 会话。</summary>
    public bool IsConnected => _lifetime.IsConnected;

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
            nodePath ?? McpProtocol.DefaultNodePath,
            full,
            Path.GetDirectoryName(full) ?? Path.GetFullPath("."));
        await connection.ConnectCoreAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        var client = RequireClient();
        if (!forceRefresh && _cachedTools != null && DateTime.UtcNow - _cacheTimestamp < CacheTtl)
            return _cachedTools;

        // 投影单源（DUP-11/ERR-15）：schema 经 McpProtocol 保留，禁在本类自建 McpToolInfo。
        var tools = McpProtocol.ToToolInfos(
            (await client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false)).Select(t => t.ProtocolTool));

        _cachedTools = tools.ToArray();
        _cacheTimestamp = DateTime.UtcNow;
        return _cachedTools;
    }

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(string toolName, string? argumentsJson, CancellationToken ct = default)
        => CallToolAsync(toolName, argumentsJson, context: null, ct);

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        McpCallContext? context,
        CancellationToken ct = default)
    {
        var client = RequireClient();
        return McpProtocol.ExecuteCallAsync(
            toolName, argumentsJson, context,
            (args, sdkProgress, options, token) => client.CallToolAsync(toolName, args, sdkProgress, options, token),
            ct);
    }


    /// <summary>
    /// 与具体端点 / 传输无关的入参解析与 content 提取已收敛至 <see cref="McpProtocol"/>（SingleImplementation / TH-12）；
    /// 连接 / 生命周期收敛至 <see cref="McpClientLifetime{T}"/>（DUP-12）。
    /// </summary>
    private async Task ConnectCoreAsync(CancellationToken ct)
    {
        await _lifetime.EnsureAsync(
            async token =>
            {
                var transport = new StdioClientTransport(new StdioClientTransportOptions
                {
                    Command = _nodePath,
                    Arguments = new[] { _bridgeScriptPath },
                    WorkingDirectory = _workingDirectory,
                });

                return await McpClient.CreateAsync(transport, new McpClientOptions(), cancellationToken: token)
                    .ConfigureAwait(false);
            },
            ct).ConfigureAwait(false);
    }

    private McpClient RequireClient()
    {
        var client = _lifetime.Value;
        if (client is null)
            throw new InvalidOperationException("MCPBridge 未连接。请先调用 ConnectAsync()。");
        return client;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _cachedTools = null;
        await _lifetime.DisposeAsync().ConfigureAwait(false);
    }
}
