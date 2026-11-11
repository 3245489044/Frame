namespace Modules.Threading.Orchestration;

/// <summary>
/// 编排运行时实现：组合根创建一次，负责车道装配、交付派发、观测与有界释放。
/// <para>不新建线程池；车道即既有原语之上的策略层（并发/队列/预算/合并/代际）。</para>
/// </summary>
public sealed class ThreadingRuntime : IThreadingRuntime
{
    private readonly ThreadingRuntimeOptions _options;
    private readonly Dictionary<ThreadLane, IWorkLane> _lanes = new();
    private readonly Dictionary<WorkAffinity, IThreadDispatcher> _dispatchers = new();

    private int _started;
    private int _disposed;

    public ThreadingRuntime(ThreadingRuntimeOptions? options = null)
    {
        _options = (options ?? ThreadingRuntimeOptions.CreateDefault()).Validate();
        UiThreadId = _options.UiThreadId;

        var uiDispatcher = _options.UiDispatcher ?? InlineDispatcher.Instance;
        _dispatchers[WorkAffinity.Ui] = uiDispatcher;
        // 后台/引擎的“交付”就是直接返回调用方；封送只在 Ui。
        _dispatchers[WorkAffinity.Background] = InlineDispatcher.Instance;
        _dispatchers[WorkAffinity.Engine] = InlineDispatcher.Instance;

        foreach (var lane in Enum.GetValues<ThreadLane>())
        {
            var laneOptions = _options.Lane(lane);
            var mode = laneOptions.Mode ?? _options.Mode;

            IWorkLane workLane = mode == ThreadingRuntimeMode.Off
                ? new InlineWorkLane(lane, _options.TraceSink, UiThreadId)
                : lane == ThreadLane.Ui
                    ? new UiWorkLane(uiDispatcher, _options, _options.TraceSink)
                    : new BoundedWorkLane(lane, laneOptions, _options, _options.TraceSink);

            _lanes[lane] = workLane;
        }
    }

    public ThreadingRuntimeMode Mode => _options.Mode;

    public int UiThreadId { get; }

    /// <summary>运行时是否已释放（摘注册 ≠ 回收实例：消费方 Resolve 到实例后须自查）。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public IWorkLane Lane(ThreadLane lane)
        => _lanes.TryGetValue(lane, out var workLane)
            ? workLane
            : throw new InvalidOperationException($"车道 {lane} 未装配（配置校验应已拦截）。");

    public IThreadDispatcher Dispatcher(WorkAffinity affinity)
        => _dispatchers.TryGetValue(affinity, out var dispatcher) ? dispatcher : InlineDispatcher.Instance;

    public ValueTask StartAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return ValueTask.CompletedTask;
        if (Interlocked.Exchange(ref _started, 1) != 0) return ValueTask.CompletedTask;

        foreach (var lane in _lanes.Values)
        {
            if (lane is BoundedWorkLane bounded) bounded.Start();
        }

        return ValueTask.CompletedTask;
    }

    public ThreadingSnapshot Snapshot()
    {
        var lanes = new Dictionary<ThreadLane, LaneSnapshot>(_lanes.Count);
        foreach (var pair in _lanes) lanes[pair.Key] = pair.Value.Snapshot();

        return new ThreadingSnapshot(UiThreadId, _options.Mode, Volatile.Read(ref _disposed) != 0, lanes);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;

        foreach (var lane in _lanes.Values)
        {
            if (lane is not IDisposable disposable) continue;
            try
            {
                disposable.Dispose();
            }
            catch (Exception)
            {
                // 释放期单车道异常不阻断其余车道（观测已记录 LastError）。
            }
        }

        return ValueTask.CompletedTask;
    }
}
