using System;

namespace Modules.Observe;

/// <summary>一次写操作的可观测结果：HighestAck 为实测最高 ack 级别；Window 为实测收敛窗口（Applied→Converged 时长）；Result=Committed 已收敛 / Degraded 显式降级 / Failed 失败。</summary>
/// <param name="FailureType">失败异常类型名（仅 Failed；保留类型而不是堆栈全文，供上层判据按类型熔断）。</param>
/// <param name="FailureMessage">失败异常消息（单行，仅 Failed）。</param>
public sealed record ObserveOutcome(
    string ChangeId,
    string Key,
    long Version,
    AckLevel HighestAck,
    TimeSpan Window,
    ChangeResult Result,
    string? FailureType = null,
    string? FailureMessage = null);
