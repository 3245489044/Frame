using System.Diagnostics;

namespace Modules.Threading.Orchestration;

/// <summary>
/// 内联车道（回退态）：就地同步执行、无队列/无 worker、不改变调用语义。
/// <para>只用于 <see cref="ThreadingRuntimeMode.Off"/> 或单车道 <c>..._MODE=inline</c>；
/// 不施加执行预算（预算在回退态等价旧行为）。</para>
/// </summary>
public sealed class InlineWorkLane : IWorkLane
{
    private readonly IWorkTraceSink? _traceSink;
    private readonly int _uiThreadId;

    private long _completed;
    private long _rejected;
    private long _cancelled;

    public InlineWorkLane(ThreadLane lane, IWorkTraceSink? traceSink = null, int uiThreadId = 0)
    {
        Lane = lane;
        _traceSink = traceSink;
        _uiThreadId = uiThreadId;
    }

    public ThreadLane Lane { get; }

    public bool IsInline => true;

    public async ValueTask<WorkResult> RunAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var started = Stopwatch.GetTimestamp();
        var threadId = Environment.CurrentManagedThreadId;
        var outcome = WorkOutcome.Completed;
        string? error = null;

        try
        {
            await body(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            outcome = WorkOutcome.Cancelled;
            error = ex.Message;
        }
        catch (Exception ex)
        {
            outcome = WorkOutcome.Faulted;
            error = ex.GetType().Name + ": " + ex.Message;
        }

        var runMs = ElapsedMs(started);
        if (outcome == WorkOutcome.Completed) Interlocked.Increment(ref _completed);
        else if (outcome == WorkOutcome.Cancelled) Interlocked.Increment(ref _cancelled); // 取消留账，不算拒绝
        else Interlocked.Increment(ref _rejected);

        _traceSink?.Write(new WorkTraceEntry(
            ticket.Id, Lane, ticket.Affinity, ticket.Cost, ticket.Purpose, ticket.CorrelationId,
            ticket.Generation, 0, runMs,
            (int)(ticket.FreshnessDeadline?.TotalMilliseconds ?? 0),
            (int)(ticket.ExecutionDeadline?.TotalMilliseconds ?? 0),
            outcome, WorkReasonCode.None, threadId, _uiThreadId, error));

        return new WorkResult(outcome, ticket.Generation, WorkReasonCode.None, error, 0, runMs, threadId);
    }

    /// <summary>inline 车道无合并键记账（无队列/无代际），空操作。</summary>
    public void ForgetKey(string key)
    {
    }

    public LaneSnapshot Snapshot()
        => new(Lane.ToString(), 0, 0, Interlocked.Read(ref _completed), 0, 0, Interlocked.Read(ref _rejected),
            Interlocked.Read(ref _cancelled), 0, 0, 0, null, null);

    private static double ElapsedMs(long started)
        => (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
}
