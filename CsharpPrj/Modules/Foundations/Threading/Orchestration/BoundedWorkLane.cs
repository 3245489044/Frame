using System.Diagnostics;

namespace Modules.Threading.Orchestration;

/// <summary>
/// 有界工作车道：固定 worker + 有界队列 + 合并/代际 + 预算 + 观测。
/// <para>复用边界：预算判定对齐 <see cref="DeadlineScope"/>；worker 线程模型对齐
/// <see cref="SingleWriterActor{TResource}"/>（专用后台线程，工作体以同步执行为主）；
/// 不新建线程池、不接管消息泵。</para>
/// </summary>
public sealed class BoundedWorkLane : IWorkLane, IDisposable
{
    private sealed class WorkItem
    {
        public required WorkTicket Ticket { get; init; }
        public required Func<CancellationToken, ValueTask> Body { get; init; }
        public required TaskCompletionSource<WorkResult> Completion { get; init; }
        public required long EnqueuedTimestamp { get; init; }
        public required CancellationToken CallerToken { get; init; }
    }

    private readonly ThreadLane _lane;
    private readonly LaneOptions _options;
    private readonly ThreadingRuntimeOptions _runtimeOptions;
    private readonly IWorkTraceSink? _traceSink;
    private readonly object _sync = new();
    private readonly LinkedList<WorkItem> _queue = new();
    private readonly Dictionary<string, long> _latest = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _items = new(0);
    private readonly SemaphoreSlim _space;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Thread> _workers = new();
    private readonly double[] _runSamples = new double[256];

    private int _sampleIndex;
    private int _sampleCount;
    private int _queued;
    private int _running;
    private long _completed;
    private long _superseded;
    private long _dropped;
    private long _rejected;
    private double _maxQueueMs;
    private string? _lastError;
    private long _lastErrorUtcTicks;
    private long _lastTraceTimestamp;
    private int _traceCount;
    private int _disposed;
    private int _started;

    public BoundedWorkLane(
        ThreadLane lane,
        LaneOptions laneOptions,
        ThreadingRuntimeOptions runtimeOptions,
        IWorkTraceSink? traceSink = null)
    {
        _lane = lane;
        _options = laneOptions ?? throw new ArgumentNullException(nameof(laneOptions));
        _runtimeOptions = runtimeOptions ?? throw new ArgumentNullException(nameof(runtimeOptions));
        _traceSink = traceSink;

        if (_options.MaxConcurrency <= 0)
            throw new ArgumentOutOfRangeException(nameof(laneOptions), "MaxConcurrency 必须 > 0（INV-2）");
        if (_options.QueueCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(laneOptions), "QueueCapacity 必须 > 0（INV-2）");

        _space = new SemaphoreSlim(0, _options.QueueCapacity);
    }

    public ThreadLane Lane => _lane;

    public bool IsInline => false;

    /// <summary>启动固定 worker（幂等）；首次 <see cref="RunAsync(WorkTicket, Func{CancellationToken, ValueTask})"/> 也会自动启动。</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;

        for (var i = 0; i < _options.MaxConcurrency; i++)
        {
            var worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = $"lane-{_lane}-{i}"
            };
            _workers.Add(worker);
            worker.Start();
        }
    }

    public ValueTask<WorkResult> RunAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body)
        => RunCoreAsync(ticket, body, CancellationToken.None);

    /// <summary>带调用方取消令牌的入口（取消即 <c>Cancelled</c>，不影响其它工作项）。</summary>
    public ValueTask<WorkResult> RunAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body, CancellationToken callerToken)
        => RunCoreAsync(ticket, body, callerToken);

    private ValueTask<WorkResult> RunCoreAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body, CancellationToken callerToken)
    {
        ArgumentNullException.ThrowIfNull(body);

        if (Volatile.Read(ref _disposed) != 0)
            return Rejected(ticket, WorkReasonCode.RuntimeDisposed, "车道已释放");

        var mode = _options.Mode ?? _runtimeOptions.Mode;
        if (!WorkTicketAdmission.TryAdmit(in ticket, _runtimeOptions, mode, out var rejected, out var shadowViolation))
            return new ValueTask<WorkResult>(Task.FromResult(rejected));

        if (shadowViolation is { } violation)
            RecordError(violation.ToCode());

        var item = new WorkItem
        {
            Ticket = ticket,
            Body = body,
            Completion = new TaskCompletionSource<WorkResult>(TaskCreationOptions.RunContinuationsAsynchronously),
            EnqueuedTimestamp = Stopwatch.GetTimestamp(),
            CallerToken = callerToken
        };

        if (!string.IsNullOrEmpty(ticket.CoalesceKey))
        {
            WorkItem? replaced = null;
            lock (_sync)
            {
                if (_latest.TryGetValue(ticket.CoalesceKey!, out var latest))
                {
                    if (ticket.Generation < latest)
                        return Rejected(ticket, WorkReasonCode.GenerationRegression, "同键代际回退被拒绝（INV-10）");

                    if (ticket.Generation == latest)
                        return Rejected(ticket, WorkReasonCode.Duplicate, "同键同代际重复（零增益重复）");
                }

                _latest[ticket.CoalesceKey!] = ticket.Generation;

                for (var node = _queue.First; node is not null; node = node.Next)
                {
                    if (!string.Equals(node.Value.Ticket.CoalesceKey, ticket.CoalesceKey, StringComparison.Ordinal))
                        continue;

                    replaced = node.Value;
                    _queue.Remove(node);
                    Interlocked.Decrement(ref _queued);
                    break;
                }
            }

            if (replaced is not null)
            {
                Interlocked.Increment(ref _superseded);
                replaced.Completion.TrySetResult(new WorkResult(
                    WorkOutcome.Superseded, replaced.Ticket.Generation, WorkReasonCode.Duplicate,
                    "被同键更新代际取代", 0, 0, Environment.CurrentManagedThreadId));
                ReleaseSpace();
            }
        }

        Start();

        if (!TryEnqueue(item, in ticket, callerToken, out var immediate))
            return new ValueTask<WorkResult>(Task.FromResult(immediate));

        try
        {
            _items.Release();
        }
        catch (ObjectDisposedException)
        {
            return Rejected(ticket, WorkReasonCode.RuntimeDisposed, "车道已释放");
        }

        return new ValueTask<WorkResult>(item.Completion.Task);
    }

    /// <summary>
    /// 释放某合并键的代际记账（窗口关闭时调用，避免 <see cref="_latest"/> 随窗口反复创建而缓慢增长）。
    /// <para>只移除记账；已入队/在飞工作不受影响，清理后同键可从任意代际重新开始（不再判回退/重复）。</para>
    /// </summary>
    public void ForgetKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return;

        lock (_sync)
        {
            _latest.Remove(key);
        }
    }

    private bool TryEnqueue(WorkItem item, in WorkTicket ticket, CancellationToken callerToken, out WorkResult immediate)
    {
        immediate = default;

        while (true)
        {
            WorkItem? evicted = null;
            var placed = false;
            var full = false;

            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    Interlocked.Increment(ref _rejected);
                    immediate = WorkResult.Rejected(ticket.Generation, WorkReasonCode.RuntimeDisposed, "车道已释放", Environment.CurrentManagedThreadId);
                    return false;
                }

                if (_queue.Count < _options.QueueCapacity)
                {
                    _queue.AddLast(item);
                    Interlocked.Increment(ref _queued);
                    placed = true;
                }
                else
                {
                    full = true;
                }
            }

            if (placed) return true;
            if (!full) continue;

            switch (_options.DropPolicy)
            {
                case WorkDropPolicy.RejectNewest:
                    Interlocked.Increment(ref _rejected);
                    immediate = WorkResult.Rejected(ticket.Generation, WorkReasonCode.QueueFull, "队列已满（RejectNewest）", Environment.CurrentManagedThreadId);
                    return false;

                case WorkDropPolicy.DropOldest:
                    lock (_sync)
                    {
                        if (_queue.First is { } first)
                        {
                            evicted = first.Value;
                            _queue.RemoveFirst();
                            Interlocked.Decrement(ref _queued);
                        }

                        if (_queue.Count < _options.QueueCapacity)
                        {
                            _queue.AddLast(item);
                            Interlocked.Increment(ref _queued);
                            placed = true;
                        }
                    }

                    if (evicted is not null)
                    {
                        Interlocked.Increment(ref _dropped);
                        evicted.Completion.TrySetResult(new WorkResult(
                            WorkOutcome.Dropped, evicted.Ticket.Generation, WorkReasonCode.QueueEvicted,
                            "队列满，丢弃最旧（DropOldest）", 0, 0, Environment.CurrentManagedThreadId));
                        ReleaseSpace();
                    }

                    if (placed) return true;
                    continue;

                default:
                    var waitMs = ResolveBlockWaitMs(in ticket);
                    bool hasSpace;
                    try
                    {
                        hasSpace = _space.Wait(waitMs, callerToken);
                    }
                    catch (OperationCanceledException ex)
                    {
                        Interlocked.Increment(ref _rejected);
                        immediate = new WorkResult(WorkOutcome.Cancelled, ticket.Generation, WorkReasonCode.LaneStopped, ex.Message, 0, 0, Environment.CurrentManagedThreadId);
                        return false;
                    }

                    if (!hasSpace)
                    {
                        Interlocked.Increment(ref _rejected);
                        immediate = WorkResult.Rejected(ticket.Generation, WorkReasonCode.QueueFull, "等待队列空位超时（BlockProducer）", Environment.CurrentManagedThreadId);
                        return false;
                    }

                    break;
            }
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            try
            {
                _items.Wait(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            WorkItem? item = null;
            lock (_sync)
            {
                if (_queue.First is { } first)
                {
                    item = first.Value;
                    _queue.RemoveFirst();
                    Interlocked.Decrement(ref _queued);
                }
            }

            ReleaseSpace();
            if (item is null) continue;

            Execute(item);
        }
    }

    private void Execute(WorkItem item)
    {
        Interlocked.Increment(ref _running);

        var queueMs = ElapsedMs(item.EnqueuedTimestamp);
        var executionMs = (int)Math.Clamp(item.Ticket.ExecutionDeadline?.TotalMilliseconds ?? 0d, 0d, int.MaxValue);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, item.CallerToken);
        if (executionMs > 0) linked.CancelAfter(executionMs);
        using var deadline = DeadlineScope.Begin($"lane:{_lane}", executionMs, linked.Token);

        var started = Stopwatch.GetTimestamp();
        var outcome = WorkOutcome.Completed;
        var reason = WorkReasonCode.None;
        string? error = null;

        try
        {
            var task = item.Body(linked.Token).AsTask();
            var finished = task.IsCompleted;

            if (!finished)
            {
                try
                {
                    // 专用 worker 线程上做有界等待：到期即判 TimedOut，不无限占线程。
                    finished = executionMs > 0
                        ? task.Wait(executionMs, linked.Token)
                        : task.Wait(Timeout.Infinite, linked.Token);
                }
                catch (OperationCanceledException)
                {
                    finished = false;
                }
            }

            if (!finished)
            {
                if (_cts.IsCancellationRequested || item.CallerToken.IsCancellationRequested)
                {
                    outcome = WorkOutcome.Cancelled;
                    reason = WorkReasonCode.LaneStopped;
                    error = "取消（车道停止或调用方取消）";
                }
                else
                {
                    outcome = WorkOutcome.TimedOut;
                    error = deadline.Expired ? $"执行预算耗尽（{deadline.Phase}）" : "执行预算耗尽";
                }

                Observe(task);
            }
            else
            {
                task.GetAwaiter().GetResult();
            }
        }
        catch (OperationCanceledException ex)
        {
            if (_cts.IsCancellationRequested || item.CallerToken.IsCancellationRequested)
            {
                outcome = WorkOutcome.Cancelled;
                reason = WorkReasonCode.LaneStopped;
            }
            else
            {
                outcome = WorkOutcome.TimedOut;
            }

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
            var runMs = ElapsedMs(started);
            var threadId = Environment.CurrentManagedThreadId;
            RecordRun(runMs, queueMs);

            if (outcome == WorkOutcome.Completed) Interlocked.Increment(ref _completed);
            else Interlocked.Increment(ref _rejected);

            if (outcome != WorkOutcome.Completed) RecordError(error ?? outcome.ToString());

            EmitTrace(item, outcome, reason, error, queueMs, runMs, threadId);
            item.Completion.TrySetResult(new WorkResult(outcome, item.Ticket.Generation, reason, error, queueMs, runMs, threadId));
        }
    }

    private void RecordRun(double runMs, double queueMs)
    {
        lock (_sync)
        {
            _runSamples[_sampleIndex] = runMs;
            _sampleIndex = (_sampleIndex + 1) % _runSamples.Length;
            if (_sampleCount < _runSamples.Length) _sampleCount++;
            if (queueMs > _maxQueueMs) _maxQueueMs = queueMs;
        }
    }

    private void EmitTrace(WorkItem item, WorkOutcome outcome, WorkReasonCode reason, string? error, double queueMs, double runMs, int threadId)
    {
        var sink = _traceSink;
        if (sink is null || !_runtimeOptions.TraceEnabled) return;

        var now = Stopwatch.GetTimestamp();
        var sampleEvery = _runtimeOptions.TraceSampleEveryMs;
        if (outcome == WorkOutcome.Completed && Volatile.Read(ref _traceCount) > 0 && sampleEvery > 0)
        {
            var sinceMs = (now - Interlocked.Read(ref _lastTraceTimestamp)) * 1000d / Stopwatch.Frequency;
            if (sinceMs < sampleEvery) return;
        }

        Interlocked.Exchange(ref _lastTraceTimestamp, now);
        Interlocked.Increment(ref _traceCount);

        sink.Write(new WorkTraceEntry(
            item.Ticket.Id, _lane, item.Ticket.Affinity, item.Ticket.Cost, item.Ticket.Purpose,
            item.Ticket.CorrelationId, item.Ticket.Generation, queueMs, runMs,
            (int)(item.Ticket.FreshnessDeadline?.TotalMilliseconds ?? 0),
            (int)(item.Ticket.ExecutionDeadline?.TotalMilliseconds ?? 0),
            outcome, reason, threadId, _runtimeOptions.UiThreadId, error));
    }

    private void RecordError(string message)
    {
        lock (_sync)
        {
            _lastError = message;
            _lastErrorUtcTicks = DateTimeOffset.UtcNow.UtcDateTime.Ticks;
        }
    }

    public LaneSnapshot Snapshot()
    {
        double maxQueue;
        double p95;
        string? lastError;
        DateTimeOffset? lastErrorAt;

        lock (_sync)
        {
            maxQueue = _maxQueueMs;
            p95 = ComputeP95Locked();
            lastError = _lastError;
            lastErrorAt = _lastErrorUtcTicks == 0 ? null : new DateTimeOffset(_lastErrorUtcTicks, TimeSpan.Zero);
        }

        return new LaneSnapshot(
            _lane.ToString(),
            Volatile.Read(ref _queued),
            Volatile.Read(ref _running),
            Interlocked.Read(ref _completed),
            Interlocked.Read(ref _superseded),
            Interlocked.Read(ref _dropped),
            Interlocked.Read(ref _rejected),
            maxQueue,
            p95,
            0,
            lastError,
            lastErrorAt);
    }

    private double ComputeP95Locked()
    {
        if (_sampleCount == 0) return 0d;

        var count = Math.Min(_sampleCount, _runSamples.Length);
        var copy = new double[count];
        Array.Copy(_runSamples, copy, count);
        Array.Sort(copy);

        var index = (int)Math.Ceiling(count * 0.95) - 1;
        if (index < 0) index = 0;
        if (index >= count) index = count - 1;
        return copy[index];
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        // 唤醒所有阻塞在队列上的 worker（取消后它们会走 OCE 退出）。
        for (var i = 0; i < _workers.Count; i++)
        {
            try
            {
                _items.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }

        foreach (var worker in _workers)
        {
            try
            {
                worker.Join(2000);
            }
            catch (ThreadStateException)
            {
            }
        }

        List<WorkItem> pending;
        lock (_sync)
        {
            pending = new List<WorkItem>(_queue);
            _queue.Clear();
            _queued = 0;
        }

        foreach (var item in pending)
        {
            item.Completion.TrySetResult(new WorkResult(
                WorkOutcome.Cancelled, item.Ticket.Generation, WorkReasonCode.LaneStopped,
                "车道已释放", 0, 0, Environment.CurrentManagedThreadId));
        }

        _items.Dispose();
        _space.Dispose();
        _cts.Dispose();
    }

    private ValueTask<WorkResult> Rejected(in WorkTicket ticket, WorkReasonCode reason, string message)
    {
        Interlocked.Increment(ref _rejected);
        RecordError($"{reason.ToCode()}: {message}");
        return new ValueTask<WorkResult>(Task.FromResult(
            WorkResult.Rejected(ticket.Generation, reason, $"{reason.ToCode()}: {message}", Environment.CurrentManagedThreadId)));
    }

    private void ReleaseSpace()
    {
        if (_space.CurrentCount >= _options.QueueCapacity) return;

        try
        {
            _space.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static int ResolveBlockWaitMs(in WorkTicket ticket)
    {
        var milliseconds = ticket.ExecutionDeadline?.TotalMilliseconds ?? 2000d;
        return (int)Math.Clamp(milliseconds, 1d, 60000d);
    }

    private static void Observe(Task task)
    {
        if (task.IsCompleted) return;

        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static double ElapsedMs(long started)
        => (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
}
