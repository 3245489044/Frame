namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作执行结果：携带结果分类、代际、原因码与耗时/线程事实（供 WorkTrace 与验收复算）。
/// </summary>
public readonly record struct WorkResult(
    WorkOutcome Outcome,
    long Generation,
    WorkReasonCode Reason,
    string? Error,
    double QueueMs,
    double RunMs,
    int ThreadId)
{
    /// <summary>仅在真正完成并交付时为 true（被取代/丢弃不算成功）。</summary>
    public bool Succeeded => Outcome == WorkOutcome.Completed;

    public static WorkResult Rejected(long generation, WorkReasonCode reason, string message, int threadId)
        => new(WorkOutcome.Rejected, generation, reason, message, 0, 0, threadId);
}
