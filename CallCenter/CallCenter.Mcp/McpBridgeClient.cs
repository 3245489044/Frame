using System.IO;

namespace CallCenter.Mcp;

/// <summary>
/// 到 MCPBridge（Node stdio MCP server）的<b>懒连接</b> <see cref="IMcpToolClient"/>（SingleImplementation / TH-12）。
/// 收敛此前 Agent 侧 <c>McpClientManager</c> 的职责：入口脚本解析（未显式给定时经 <see cref="McpBridgeLocator"/> 单一权威定位）、
/// 首次使用才 <see cref="ConnectAsync"/> 拉起 node + stdio（不在构造时触网/拉进程），真实连接委托 <see cref="McpClientConnection"/>。
/// 本类型为纯平台层 MCP 逻辑，不依赖任何 Agent/FileDriven 抽象；调用方负责 DisposeAsync 释放 node 进程。
/// </summary>
public sealed class McpBridgeClient : IMcpToolClient
{
    private readonly string _nodePath;
    private readonly string? _bridgeScriptPath; // null → 首次连接经 McpBridgeLocator 定位（单一权威）
    private readonly McpClientLifetime<McpClientConnection> _lifetime = new();

    /// <param name="nodePath">node 可执行（缺省 "node"）。</param>
    /// <param name="bridgeScriptPath">MCPBridge 入口脚本（可空：未显式给定时于首次连接经 McpBridgeLocator 定位）。</param>
    public McpBridgeClient(string? nodePath = null, string? bridgeScriptPath = null)
    {
        _nodePath = nodePath ?? McpProtocol.DefaultNodePath;
        _bridgeScriptPath = bridgeScriptPath;
    }

    /// <summary>是否已建立 MCP 会话。</summary>
    public bool IsConnected => _lifetime.IsConnected;

    /// <summary>解析入口脚本绝对路径并建立连接（spawn node MCPBridge；入口缺失抛 <see cref="FileNotFoundException"/>）。幂等。</summary>
    public async Task ConnectAsync(CancellationToken ct = default)
        => await EnsureConnectedAsync(ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(bool forceRefresh = false, CancellationToken ct = default)
        => await (await EnsureConnectedAsync(ct).ConfigureAwait(false)).ListToolsAsync(forceRefresh, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<McpCallResponse> CallToolAsync(string toolName, string? argumentsJson, CancellationToken ct = default)
        => CallToolAsync(toolName, argumentsJson, context: null, ct);

    /// <inheritdoc />
    public async Task<McpCallResponse> CallToolAsync(
        string toolName,
        string? argumentsJson,
        McpCallContext? context,
        CancellationToken ct = default)
        => await (await EnsureConnectedAsync(ct).ConfigureAwait(false))
            .CallToolAsync(toolName, argumentsJson, context, ct)
            .ConfigureAwait(false);

    /// <summary>懒连接（幂等；并发只建一个会话）—— 单门闩在 <see cref="McpClientLifetime{T}"/>（DUP-12/DUP-16）。</summary>
    private Task<McpClientConnection> EnsureConnectedAsync(CancellationToken ct)
        => _lifetime.EnsureAsync(
            token => McpClientConnection.ConnectAsync(ResolveBridgeScript(), _nodePath, token),
            ct);

    private string ResolveBridgeScript()
    {
        // 显式路径（测试/覆盖用）→ 直接取绝对路径；相对路径以当前目录为基准。
        if (_bridgeScriptPath is not null)
            return Path.GetFullPath(_bridgeScriptPath);

        // 未显式指定：经 CallCenter.Mcp.McpBridgeLocator 单一权威定位（SingleImplementation）。
        var located = McpBridgeLocator.ResolveScriptPath();
        if (located is null)
            throw new FileNotFoundException(
                $"未定位到 MCPBridge 入口脚本：已按候选根逐一上溯查找 [{McpBridgeLocator.DescribeCandidates()}]，均不存在。"
                + "产物确实存在却报此错 ⇒ 定位根前缀与本仓布局不一致；确实不存在才需构建 MCPBridge 项目。",
                McpBridgeLocator.BridgeScriptRelativePath);
        return located;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _lifetime.DisposeAsync();
}
