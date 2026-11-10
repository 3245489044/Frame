using System;
using System.Threading;
using CallCenter.Core.Tools;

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
    private static long _identityMissing;

    /// <summary>计数器快照（NEW-01：用例按 delta 复算，不受同进程其他调用污染）。</summary>
    /// <param name="StructuredFallback">结构化回落次数。</param>
    /// <param name="StructuredResult">结构化命中次数。</param>
    /// <param name="ProgressForwarded">进度帧转发次数。</param>
    /// <param name="CancelDelivered">宿主截止取消交付次数。</param>
    /// <param name="IdentityMissing">宿主身份未注入（<c>_meta</c> 全缺）次数。</param>
    /// <param name="ProgressSinkFailure">进度接收器抛异常次数（RED-10 的可见出口；单写点 = ToolProgressRelay）。</param>
    public readonly record struct Counters(
        long StructuredFallback, long StructuredResult, long ProgressForwarded,
        long CancelDelivered, long IdentityMissing, long ProgressSinkFailure);

    /// <summary>取当前计数快照（与 <see cref="Delta"/> 配对使用）。</summary>
    public static Counters Snapshot()
        => new(
            Interlocked.Read(ref _structuredFallbacks),
            Interlocked.Read(ref _structuredResults),
            Interlocked.Read(ref _progressForwarded),
            Interlocked.Read(ref _cancelDelivered),
            Interlocked.Read(ref _identityMissing),
            ToolProgressDiagnostics.SinkFailureCount);

    /// <summary>自基线以来的增量（用例判据载体；负值视为 0，不静默回绕）。</summary>
    public static Counters Delta(Counters baseline)
    {
        var now = Snapshot();
        return new Counters(
            Math.Max(0, now.StructuredFallback - baseline.StructuredFallback),
            Math.Max(0, now.StructuredResult - baseline.StructuredResult),
            Math.Max(0, now.ProgressForwarded - baseline.ProgressForwarded),
            Math.Max(0, now.CancelDelivered - baseline.CancelDelivered),
            Math.Max(0, now.IdentityMissing - baseline.IdentityMissing),
            Math.Max(0, now.ProgressSinkFailure - baseline.ProgressSinkFailure));
    }

    /// <summary>结构化面缺失且文本不可解析的回落次数（单调增）。</summary>
    public static long StructuredFallbackCount => Interlocked.Read(ref _structuredFallbacks);

    /// <summary>结构化结果命中次数（<c>StructuredContent</c> 优先路径；单调增）。</summary>
    public static long StructuredResultCount => Interlocked.Read(ref _structuredResults);

    /// <summary>向调用方转发的进度帧数（单调增；长调用用例判据 <c>McpProgressForwarded&gt;0</c>）。</summary>
    public static long ProgressForwardedCount => Interlocked.Read(ref _progressForwarded);

    /// <summary>按宿主截止交付取消的次数（单调增；取消用例判据 <c>McpCancelDelivered=1</c>）。</summary>
    public static long CancelDeliveredCount => Interlocked.Read(ref _cancelDelivered);

    /// <summary>宿主身份未注入次数（<c>_meta</c> 全缺；&gt;0 即「身份未知被压平」的可见出口）。</summary>
    public static long IdentityMissingCount => Interlocked.Read(ref _identityMissing);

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

    /// <summary>记录一次宿主身份全缺（<c>_meta</c> 未注入；可见化，禁静默当"第 0 轮/空身份"）。</summary>
    public static void IdentityMissing() => Interlocked.Increment(ref _identityMissing);

    /// <summary>清零全部计数（测试/用例隔离；不改变事件订阅）。</summary>
    public static void Reset()
    {
        Interlocked.Exchange(ref _structuredFallbacks, 0);
        Interlocked.Exchange(ref _structuredResults, 0);
        Interlocked.Exchange(ref _progressForwarded, 0);
        Interlocked.Exchange(ref _cancelDelivered, 0);
        Interlocked.Exchange(ref _identityMissing, 0);
    }
}
