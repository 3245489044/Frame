using System.Diagnostics;

namespace Modules.Threading.Orchestration;

/// <summary>
/// UI 车道：不持有 worker，交付经宿主注入的 <see cref="IThreadDispatcher"/>（消息泵）执行。
/// <para>只允许 Cost=Low；<c>UiOverBudget</c> 记录超预算次数（不可抢占，只能可见化）。</para>
/// </summary>
public sealed class UiWorkLane : IWorkLane
{
    private readonly IThreadDispatcher _dispatcher;
    private readonly ThreadingRuntimeOptions _options;
    private readonly IWorkTraceSink? _traceSink;

    private int _queued;
    private int _running;
    private long _completed;
    private long _rejected;
    private long _cancelled;
    private int _uiOverBudget;
    private string? _lastError;
    private long _lastErrorUtcTicks;

    public UiWorkLane(IThreadDispatcher dispatcher, ThreadingRuntimeOptions options, IWorkTraceSink? traceSink = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _traceSink = traceSink;
    }

    public ThreadLane Lane => ThreadLane.Ui;

    public bool IsInline => false;

    public ValueTask<WorkResult> RunAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body)
    {
        ArgumentNullException.ThrowIfNull(body);

        if (!WorkTicketAdmission.TryAdmit(in ticket, _options, _options.Mode, out var rejected, out var shadowViolation))
        {
            Interlocked.Increment(ref _rejected);
            return new ValueTask<WorkResult>(Task.FromResult(rejected));
        }

        if (shadowViolation is { } violation) RecordError(violation.ToCode());

        var tcs = new TaskCompletionSource<WorkResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _queued);

        try
        {
            _dispatcher.Post(() => _ = ExecuteAsync(ticket, body, tcs));
        }
        catch (Exception ex)
        {
            Interlocked.Decrement(ref _queued);
            Interlocked.Increment(ref _rejected);
            RecordError(ex.GetType().Name + ": " + ex.Message);
            return new ValueTask<WorkResult>(Task.FromResult(WorkResult.Rejected(
                ticket.Generation, WorkReasonCode.LaneStopped, ex.Message, Environment.CurrentManagedThreadId)));
        }

        return new ValueTask<WorkResult>(tcs.Task);
    }

    private async Task ExecuteAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body, TaskCompletionSource<WorkResult> tcs)
    {
        Interlocked.Decrement(ref _queued);
        Interlocked.Increment(ref _running);

        var started = Stopwatch.GetTimestamp();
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
        finally
        {
            Interlocked.Decrement(ref _running);
            var runMs = (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
            var threadId = Environment.CurrentManagedThreadId;

            if (runMs > _options.UiBudgetMs) Interlocked.Increment(ref _uiOverBudget);

            if (outcome == WorkOutcome.Completed)
            {
                Interlocked.Increment(ref _completed);
            }
            else if (outcome == WorkOutcome.Cancelled)
            {
                // 取消是外部意图，不是错误：留账但不进拒绝数、不改写 LastError。
                Interlocked.Increment(ref _cancelled);
            }
            else
            {
                Interlocked.Increment(ref _rejected);
                RecordError(error ?? outcome.ToString());
            }

            _traceSink?.Write(new WorkTraceEntry(
                ticket.Id, ThreadLane.Ui, ticket.Affinity, ticket.Cost, ticket.Purpose, ticket.CorrelationId,
                ticket.Generation, 0, runMs,
                (int)(ticket.FreshnessDeadline?.TotalMilliseconds ?? 0),
                (int)(ticket.ExecutionDeadline?.TotalMilliseconds ?? 0),
                outcome, WorkReasonCode.None, threadId, _options.UiThreadId, error));

            tcs.TrySetResult(new WorkResult(outcome, ticket.Generation, WorkReasonCode.None, error, 0, runMs, threadId));
        }
    }

    /// <summary>UI 车道无合并键记账（无队列/无代际），空操作。</summary>
    public void ForgetKey(string key)
    {
    }

    private void RecordError(string message)
    {
        _lastError = message;
        Interlocked.Exchange(ref _lastErrorUtcTicks, DateTimeOffset.UtcNow.UtcDateTime.Ticks);
    }

    public LaneSnapshot Snapshot()
    {
        var ticks = Interlocked.Read(ref _lastErrorUtcTicks);
        return new LaneSnapshot(
            ThreadLane.Ui.ToString(),
            Volatile.Read(ref _queued),
            Volatile.Read(ref _running),
            Interlocked.Read(ref _completed),
            0,
            0,
            Interlocked.Read(ref _rejected),
            Interlocked.Read(ref _cancelled),
            0,
            0,
            Volatile.Read(ref _uiOverBudget),
            _lastError,
            ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero));
    }
}
