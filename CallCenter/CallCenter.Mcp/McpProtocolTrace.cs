using System.Threading;

namespace CallCenter.Mcp;

/// <summary>
/// MCP 协议面取证计数器（平台层；零业务状态）。
/// <para>用于结构化回落等「静默不得」事实的可见化：计数供门禁/诊断复算，事件供宿主订阅。</para>
/// </summary>
public static class McpProtocolTrace
{
    private static long _structuredFallbacks;
    private static long _structuredResults;
    private static long _progressForwarded;
    private static long _cancelDelivered;

    /// <summary>结构化面缺失且文本不可解析的回落次数（单调增）。</summary>
    public static long StructuredFallbackCount => Interlocked.Read(ref _structuredFallbacks);

    /// <summary>结构化结果命中次数（<c>StructuredContent</c> 优先路径；单调增）。</summary>
    public static long StructuredResultCount => Interlocked.Read(ref _structuredResults);

    /// <summary>向调用方转发的进度帧数（单调增；长调用用例判据 <c>McpProgressForwarded&gt;0</c>）。</summary>
    public static long ProgressForwardedCount => Interlocked.Read(ref _progressForwarded);

    /// <summary>按宿主截止交付取消的次数（单调增；取消用例判据 <c>McpCancelDelivered=1</c>）。</summary>
    public static long CancelDeliveredCount => Interlocked.Read(ref _cancelDelivered);

    /// <summary>回落事件（toolName；宿主可订阅写日志）。</summary>
    public static event Action<string>? StructuredFallbackObserved;

    /// <summary>记录一次结构化回落（可见化，不静默）。</summary>
    public static void StructuredFallback(string toolName)
    {
        Interlocked.Increment(ref _structuredFallbacks);
        StructuredFallbackObserved?.Invoke(toolName);
    }

    /// <summary>记录一次结构化结果命中（单点：<see cref="McpProtocol.ExtractStructured"/>）。</summary>
    public static void StructuredResult() => Interlocked.Increment(ref _structuredResults);

    /// <summary>记录一次进度帧转发（单点：client 进度桥）。</summary>
    public static void ProgressForwarded() => Interlocked.Increment(ref _progressForwarded);

    /// <summary>记录一次按截止交付的取消（宿主截止触发，非调用方主动取消）。</summary>
    public static void CancelDelivered() => Interlocked.Increment(ref _cancelDelivered);

    /// <summary>清零全部计数（测试/用例隔离；不改变事件订阅）。</summary>
    public static void Reset()
    {
        Interlocked.Exchange(ref _structuredFallbacks, 0);
        Interlocked.Exchange(ref _structuredResults, 0);
        Interlocked.Exchange(ref _progressForwarded, 0);
        Interlocked.Exchange(ref _cancelDelivered, 0);
    }
}
