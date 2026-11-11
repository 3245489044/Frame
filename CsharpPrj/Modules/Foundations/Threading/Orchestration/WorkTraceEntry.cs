namespace Modules.Threading.Orchestration;

/// <summary>
/// 单个工作项的轨迹事实（字段与 UiStall/frame timing 可关联）。
/// <para>只承载结构事实（lane/threadId/耗时/outcome），不放执行者叙述。</para>
/// </summary>
public readonly record struct WorkTraceEntry(
    string WorkId,
    ThreadLane Lane,
    WorkAffinity Affinity,
    WorkCost Cost,
    string Purpose,
    string? CorrelationId,
    long Generation,
    double QueueMs,
    double RunMs,
    int FreshnessMs,
    int ExecutionMs,
    WorkOutcome Outcome,
    WorkReasonCode Reason,
    int ThreadId,
    int UiThreadId,
    string? Error);
