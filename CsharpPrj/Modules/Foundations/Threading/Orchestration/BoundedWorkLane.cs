using System.Diagnostics;
using Modules.Frameworks.WorkIdentity;

namespace Modules.Threading.Orchestration;

/// <summary>
/// 有界工作车道：固定 worker + 有界队列 + 合并/代际 + 预算 + 观测。
/// <para>复用边界：**执行中断只有一处**——按 <see cref="WorkTicket.ExecutionDeadline"/> 对 linked 令牌
/// <c>CancelAfter</c>，工作体按令牌自行退出，车道侧不再另立时间判据；worker 线程模型对齐
/// <see cref="SingleWriterActor{TResource}"/>（专用后台线程，工作体以同步执行为主）；
/// 不新建线程池、不接管消息泵。</para>
/// <para><b>合并语义（同 <see cref="WorkTicket.MergeKey"/>）——执行中的票不受后续票影响</b>：</para>
/// <list type="bullet">
/// <item>排队中遇到同键更新代际 ⇒ 旧票被取代（<see cref="WorkOutcome.Superseded"/>），只做一次。</item>
/// <item>正在执行的票已由 worker 在 <see cref="_sync"/> 内移出 <see cref="_queue"/>，
/// 因此不再出现在取代扫描面内 —— 「执行中被新票顶掉」在结构上不可发生；新票只能入队等待。</item>
/// <item>同键旧票执行完毕即把同键待执行票提到队首：新票是「合并等待」，不是排在别的键后面干等。</item>
/// <item>排队超过 <see cref="WorkTicket.FreshnessDeadline"/> 且同键已有更新代际 ⇒ 出队时判
/// <see cref="WorkOutcome.Dropped"/>（不执行早已过时的输入；最新票仍会执行，不饿死）。</item>
/// </list>
/// <para>以上四种出口都落 <see cref="WorkOutcome"/>，并在 <see cref="Snapshot"/> 的
/// Superseded/Dropped/Rejected 上可读（调用方据此可见化，禁静默吞掉）。</para>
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
    private readonly Dictionary<WorkKey, long> _latest = new();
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
    private long _cancelled;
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
        // 观测出口单源：显式参数优先，否则用运行期声明（此前只认显式参数 ⇒ 已配置的 sink 被静默丢弃）。
        _traceSink = traceSink ?? _runtimeOptions.TraceSink;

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
    /// 释放某作用域的代际记账（窗口关闭时调用，避免 <see cref="_latest"/> 随窗口反复创建而缓慢增长）。
    /// <para>只移除记账；已入队/在飞工作不受影响，清理后同键可从任意代际重新开始（不再判回退/重复）。</para>
    /// <para>键形态是类型化的：按旧字符串调用时，既清理 legacy 键，也清理所有同作用域标识的类型化键。</para>
    /// </summary>
    public void ForgetKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        lock (_sync)
        {
            _latest.Remove(WorkKey.Legacy(key));

            List<WorkKey>? scoped = null;
            foreach (var candidate in _latest.Keys)
            {
                if (string.Equals(candidate.Scope.Id, key, StringComparison.Ordinal))
                    (scoped ??= new List<WorkKey>()).Add(candidate);
            }

            if (scoped is null) return;
            foreach (var candidate in scoped) _latest.Remove(candidate);
        }
    }

    /// <summary>
    /// 入队（同键代际判定 + 排队票取代 + 放置）。
    /// <para>代际账只在「新票确实进入队列」的同一临界区内推进：入队失败（容量满 / 等待超时 /
    /// 已释放 / 调用方取消）时代际账与队列都不变——旧票仍然有效、同代际可重试，
    /// 不存在「旧票已取代 + 新票未执行」的中间态。</para>
    /// </summary>
    private bool TryEnqueue(WorkItem item, in WorkTicket ticket, CancellationToken callerToken, out WorkResult immediate)
    {
        immediate = default;

        while (true)
        {
            WorkItem? superseded = null;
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

                // 代际判定先行但只读：拒绝路径不改变账本，旧票不受影响。
                if (!TryAdmitGenerationLocked(in ticket, out immediate))
                    return false;

                // 取代面**只有队列**：执行中的票在 worker 的 lock 内已移出 _queue（见 WorkerLoop），
                // 所以这里任何一次命中的都是「尚未开始的排队票」。若把执行中的票也纳入取代面，
                // 正在算的结果会被丢弃而调用方只看得到 Superseded —— 这正是「票永远被顶掉」的形态。
                // 取走与放置同临界区：一旦取走，本票必定放得下（容量减一），无中间态。
                superseded = TakeQueuedKeyLocked(MergeKeyOf(in ticket));

                if (_queue.Count < _options.QueueCapacity)
                {
                    PlaceLocked(item, in ticket);
                    placed = true;
                }
                else
                {
                    full = true;
                }
            }

            if (placed)
            {
                CompleteSuperseded(superseded);
                return true;
            }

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
                            PlaceLocked(item, in ticket);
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
                        // 调用方取消：留账为 Cancelled，不算拒绝（未入队不是容量/准入决定）。
                        Interlocked.Increment(ref _cancelled);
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

    /// <summary>同键代际判定（只读，不推进账本）；拒绝时把结果写入 <paramref name="immediate"/>。</summary>
    private bool TryAdmitGenerationLocked(in WorkTicket ticket, out WorkResult immediate)
    {
        immediate = default;
        var mergeKey = MergeKeyOf(in ticket);
        if (mergeKey is null) return true;
        if (!_latest.TryGetValue(mergeKey.Value, out var latest)) return true;

        if (ticket.Generation < latest)
        {
            immediate = BuildRejection(in ticket, WorkReasonCode.GenerationRegression, "同键代际回退被拒绝（INV-10）");
            return false;
        }

        if (ticket.Generation == latest)
        {
            immediate = BuildRejection(in ticket, WorkReasonCode.Duplicate, "同键同代际重复（零增益重复）");
            return false;
        }

        return true;
    }

    /// <summary>取走队列里第一张同键待执行票（若有）；执行中的票不在队列内，故天然不在取代面。</summary>
    private WorkItem? TakeQueuedKeyLocked(WorkKey? mergeKey)
    {
        if (mergeKey is null) return null;

        for (var node = _queue.First; node is not null; node = node.Next)
        {
            if (MergeKeyOf(node.Value.Ticket) != mergeKey) continue;

            _queue.Remove(node);
            Interlocked.Decrement(ref _queued);
            return node.Value;
        }

        return null;
    }

    /// <summary>放置新票并推进同键代际账（与入队同一临界区，故「已接纳」与「已记账」不可分离）。</summary>
    private void PlaceLocked(WorkItem item, in WorkTicket ticket)
    {
        _queue.AddLast(item);
        Interlocked.Increment(ref _queued);

        var mergeKey = MergeKeyOf(in ticket);
        if (mergeKey is null) return;

        // 只进不退（INV-10）：DropOldest 的重试窗口内别的生产者可能已把同键代际推得更高。
        if (!_latest.TryGetValue(mergeKey.Value, out var latest) || ticket.Generation > latest)
            _latest[mergeKey.Value] = ticket.Generation;
    }

    /// <summary>
    /// 合并键（车道内部规范形）：类型化工作键优先，旧字符串键显式降级为 <see cref="WorkKey.Legacy"/>。
    /// <para>空键 ⇒ null（不参与合并/代次账，保持既有「无键票互不影响」语义）。</para>
    /// </summary>
    private static WorkKey? MergeKeyOf(in WorkTicket ticket) => ticket.MergeKey;

    private void CompleteSuperseded(WorkItem? superseded)
    {
        if (superseded is null) return;

        Interlocked.Increment(ref _superseded);
        superseded.Completion.TrySetResult(new WorkResult(
            WorkOutcome.Superseded, superseded.Ticket.Generation, WorkReasonCode.Duplicate,
            "被同键更新代际取代", 0, 0, Environment.CurrentManagedThreadId));
        ReleaseSpace();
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

            // 出队即判新鲜度：同键已有更新代际且本票排队已超 FreshnessDeadline ⇒ 不执行过时输入。
            // 判据只读结构事实（入队时刻 + 队列里的代际），不读执行者叙述；最新票不会被判掉（无更新代际即照常执行）。
            if (TryDropStale(item, out var stale)) { item.Completion.TrySetResult(stale); continue; }

            Execute(item);
        }
    }

    /// <summary>
    /// 陈旧票判定：<see cref="WorkTicket.FreshnessDeadline"/> 已过 ∧ 同键存在更高代际的排队票。
    /// <para>命中 ⇒ 计入 <c>Dropped</c>（与队列挤掉的计数同一账），原因码沿用受控词
    /// <see cref="WorkReasonCode.QueueEvicted"/>，message 里写清「陈旧」以便与队列满区分。</para>
    /// </summary>
    private bool TryDropStale(WorkItem item, out WorkResult result)
    {
        result = default;
        if (item.Ticket.FreshnessDeadline is not { } freshness) return false;
        var mergeKey = MergeKeyOf(item.Ticket);
        if (mergeKey is null) return false;

        var queueMs = ElapsedMs(item.EnqueuedTimestamp);
        if (queueMs <= freshness.TotalMilliseconds) return false;
        if (!HasQueuedNewerGeneration(mergeKey.Value, item.Ticket.Generation)) return false;

        Interlocked.Increment(ref _dropped);
        var error = $"陈旧票被丢弃（排队 {queueMs:F0}ms > 新鲜期 {freshness.TotalMilliseconds:F0}ms，且同键已有更新代际）";
        RecordError($"{WorkReasonCode.QueueEvicted.ToCode()}: 陈旧票（排队 {queueMs:F0}ms > 新鲜期 {freshness.TotalMilliseconds:F0}ms）");
        EmitTrace(item, WorkOutcome.Dropped, WorkReasonCode.QueueEvicted, error, queueMs, 0, Environment.CurrentManagedThreadId);
        result = new WorkResult(
            WorkOutcome.Dropped, item.Ticket.Generation, WorkReasonCode.QueueEvicted,
            error, queueMs, 0, Environment.CurrentManagedThreadId);
        return true;
    }

    /// <summary>同键是否还有更高代际在队列里（决定「陈旧票可丢」而不是「唯一票必须执行」）。</summary>
    private bool HasQueuedNewerGeneration(WorkKey mergeKey, long generation)
    {
        lock (_sync)
        {
            foreach (var node in _queue)
            {
                if (MergeKeyOf(node.Ticket) == mergeKey
                    && node.Ticket.Generation > generation) return true;
            }
        }

        return false;
    }

    private void Execute(WorkItem item)
    {
        Interlocked.Increment(ref _running);

        var queueMs = ElapsedMs(item.EnqueuedTimestamp);
        var executionMs = (int)Math.Clamp(item.Ticket.ExecutionDeadline?.TotalMilliseconds ?? 0d, 0d, int.MaxValue);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, item.CallerToken);
        if (executionMs > 0) linked.CancelAfter(executionMs);
        // 「能中断」只有这一处：定时器把 linked 令牌取消，工作体按令牌自行退出；
        // 本方法不再另开 DeadlineScope 做第二个时间判据（同数值不同源、同拍两次判定），
        // 归类只读唯一中断：linked 被取消且非车道停止/调用方取消 ⇒ TimedOut。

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

            // 结论按「取消来源」分类，而不按「工作体是否恰好正常返回」：
            // 协作式工作体在令牌取消后通常返回已完成（不是抛 OCE），若只看 task 状态，
            // 会把「被预算/生命周期中断」记成 Completed（静默成功）。
            var stopped = _cts.IsCancellationRequested || item.CallerToken.IsCancellationRequested;
            var budgetExpired = !stopped && linked.IsCancellationRequested;

            if (!finished)
            {
                if (stopped)
                {
                    outcome = WorkOutcome.Cancelled;
                    reason = WorkReasonCode.LaneStopped;
                    error = "取消（车道停止或调用方取消）";
                }
                else
                {
                    outcome = WorkOutcome.TimedOut;
                    error = $"执行预算耗尽（lane:{_lane}，{executionMs}ms）";
                }

                Observe(task);
            }
            else if (stopped)
            {
                Observe(task);
                outcome = WorkOutcome.Cancelled;
                reason = WorkReasonCode.LaneStopped;
                error = "取消（车道停止或调用方取消）";
            }
            else if (budgetExpired)
            {
                Observe(task);
                outcome = WorkOutcome.TimedOut;
                error = $"执行预算耗尽（lane:{_lane}，{executionMs}ms）";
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
            else if (outcome == WorkOutcome.Cancelled) Interlocked.Increment(ref _cancelled);
            else Interlocked.Increment(ref _rejected);

            // 取消是外部意图（车道停止 / 调用方取消），不是判据判错：只留账（计数 + trace + WorkResult），
            // 不改写 LastError —— 否则「取消」会冒充最近一次真错误，污染故障面读数。
            if (outcome != WorkOutcome.Completed && outcome != WorkOutcome.Cancelled)
                RecordError(error ?? outcome.ToString());

            EmitTrace(item, outcome, reason, error, queueMs, runMs, threadId);
            item.Completion.TrySetResult(new WorkResult(outcome, item.Ticket.Generation, reason, error, queueMs, runMs, threadId));

            // 同键旧票落地 ⇒ 同键待执行票提到队首：后到的新票是「合并等待」，不在别的键后面干等。
            PromoteQueuedKeyHead(MergeKeyOf(item.Ticket));
        }
    }

    /// <summary>把同键待执行票提到队首（只影响排队顺序，不改变任何票的结果/计数）。</summary>
    private void PromoteQueuedKeyHead(WorkKey? mergeKey)
    {
        if (mergeKey is null) return;

        lock (_sync)
        {
            for (var node = _queue.First; node is not null; node = node.Next)
            {
                if (MergeKeyOf(node.Value.Ticket) != mergeKey) continue;
                if (!ReferenceEquals(node, _queue.First))
                {
                    _queue.Remove(node);
                    _queue.AddFirst(node);
                }

                return;
            }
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
            Interlocked.Read(ref _cancelled),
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
            Interlocked.Increment(ref _cancelled);
            item.Completion.TrySetResult(new WorkResult(
                WorkOutcome.Cancelled, item.Ticket.Generation, WorkReasonCode.LaneStopped,
                "车道已释放", 0, 0, Environment.CurrentManagedThreadId));
        }

        _items.Dispose();
        _space.Dispose();
        _cts.Dispose();
    }

    private ValueTask<WorkResult> Rejected(in WorkTicket ticket, WorkReasonCode reason, string message)
        => new(Task.FromResult(BuildRejection(in ticket, reason, message)));

    private WorkResult BuildRejection(in WorkTicket ticket, WorkReasonCode reason, string message)
    {
        Interlocked.Increment(ref _rejected);
        RecordError($"{reason.ToCode()}: {message}");
        return WorkResult.Rejected(ticket.Generation, reason, $"{reason.ToCode()}: {message}", Environment.CurrentManagedThreadId);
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
