using System.Threading;

namespace CallCenter.Mcp;

/// <summary>
/// MCP 协议面取证计数器（平台层；零业务状态）。
/// <para>用于结构化回落等「静默不得」事实的可见化：计数供门禁/诊断复算，事件供宿主订阅。</para>
/// </summary>
public static class McpProtocolTrace
{
    private static long _structuredFallbacks;

    /// <summary>结构化面缺失且文本不可解析的回落次数（单调增）。</summary>
    public static long StructuredFallbackCount => Interlocked.Read(ref _structuredFallbacks);

    /// <summary>回落事件（toolName；宿主可订阅写日志）。</summary>
    public static event Action<string>? StructuredFallbackObserved;

    /// <summary>记录一次结构化回落（可见化，不静默）。</summary>
    public static void StructuredFallback(string toolName)
    {
        Interlocked.Increment(ref _structuredFallbacks);
        StructuredFallbackObserved?.Invoke(toolName);
    }
}
