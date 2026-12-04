using System.Threading.Channels;

namespace Modules.Threading;

/// <summary>
/// 单写 actor 线程框架（存储无关）：为「单个文件 / 单写资源」提供正确的并发底座。
/// 核心：一个 <b>专用后台 worker 线程</b> 独占一份资源（如 SQLite 单写连接），其它线程只做<b>提交工作项</b>、
/// 绝不触碰资源；worker 在自身线程上 FIFO 串行执行，资源永不离线程。
/// 由此从机制上消除「多执行流抢同一物理单写资源」的竞争/饿死/门超时，以及「AsyncLocal 跨 await 失效」类问题。
/// <para><b>防死锁设计（构造性）</b>：本框架的<b>工作体一律为同步体</b>（<see cref="Execute"/> 或
/// <see cref="ExecuteAsync{T}"/> 入队的 <c>Func&lt;TResource,&gt;</c>），在 worker 线程上同步跑完、绝不 await 跳线程。
/// 于是：</para>
/// (1) 重入 = <b>线程身份</b>：调用方即 worker → <b>内联同步执行</b>，同一线程天然安全、仍串行；
///     worker 线程绝不因 await 把续延抛到线程池 → 不可能出现「worker 等队列、队列等 worker」的互等死锁。
/// (2) 异步 <see cref="ExecuteAsync{T}"/> 只是<b>调用方侧</b>的"入队 + 等待完成"，入队的工作体仍是同步体。
/// 由此把旧版「worker 阻塞等异步体完成」的死锁温床从构造上移除。
/// <para>正确性边界（使用方必须遵守）：</para>
/// (1) 每个单写资源（文件）至多一个 actor；不同资源各自独立 actor，互不排队。
/// (2) worker 工作体不得<b>同步阻塞等待另一线程对该 actor 的提交</b>（worker 阻塞 → 写队列停摆 → 对端等 worker → 死锁）；
///     如需本 actor 的嵌套写，调用方已是 worker 线程会自动内联执行，安全。
/// (3) 取消令牌只作用于<b>调用方等待</b>，不中断已在 worker 上执行的工作（单写者跑完为止）。
/// </summary>
/// <typeparam name="TResource">被独占的资源类型（如 <c>SQLiteConnection</c>）；仅 worker 线程持有并访问。</typeparam>
public sealed class SingleWriterActor<TResource> : IDisposable, ISingleWriterProbe where TResource : class
{
    /// <summary>统一工作项：worker 取出后在其线程<b>同步</b>执行并完成对应等待。</summary>
    private interface IRequest
    {
        /// <summary>工作项标签（诊断：卡死时能答「卡在哪一项」）。</summary>
        string Label { get; }

        void Run(TResource resource);

        /// <summary>让调用方以失败收口（worker 死亡/丢弃在途项时必须调用，禁留下永不完成的等待）。</summary>
        void Fail(Exception error);
    }

    private sealed class Request<T> : IRequest
    {
        private readonly Func<TResource, T> _body;
        private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationToken _startCancel;
        private readonly ExecutionContext? _executionContext;

        public Request(Func<TResource, T> body, string label, CancellationToken startCancel)
        {
            _body = body;
            Label = label;
            _startCancel = startCancel;
            // 每个非内联工作项独立捕获提交方上下文；SuppressFlow 下 Capture 返回 null ⇒ 不还原任何上下文
            // （直接在当前 worker 线程同步执行），不得回落到上一个工作项的残留上下文。
            _executionContext = ExecutionContext.Capture();
        }

        public string Label { get; }

        public Task<T> Completion => _tcs.Task;

        /// <summary>worker 上同步执行（无 await、不跳线程）；结束后由 ExecutionContext.Run 还原 worker 上下文。</summary>
        public void Run(TResource resource)
        {
            if (_executionContext is null)
            {
                // Capture 为空（SuppressFlow）⇒ 无上下文可还原，直接在当前线程执行（仍不跨线程）。
                RunCore(resource);
                return;
            }

            ExecutionContext.Run(_executionContext, static state =>
            {
                var (request, currentResource) = ((Request<T> Request, TResource Resource))state!;
                request.RunCore(currentResource);
            }, (this, resource));
        }

        private void RunCore(TResource resource)
        {
            // 已完成（调用方已超时/取消而放弃等待）⇒ 结果丢弃，不再改 TCS（TrySet* 幂等）。
            if (_tcs.Task.IsCompleted) return;
            if (_startCancel.IsCancellationRequested) { _tcs.TrySetCanceled(); return; }
            try { _tcs.TrySetResult(_body(resource)); }
            catch (OperationCanceledException ex) { _tcs.TrySetCanceled(ex.CancellationToken); }
            catch (Exception ex) { _tcs.TrySetException(ex); }
        }

        public void Fail(Exception error) => _tcs.TrySetException(error);
    }

    /// <summary>默认调用方等待上限（对齐 ThreadingSqliteWriteHost.TxIdleWaitTimeout 的既有口径：
    /// 有界性属框架义务，不由每个调用方自备）。<see cref="Timeout.InfiniteTimeSpan"/> = 回退旧「无限等待」语义。</summary>
    public static readonly TimeSpan DefaultCallerWaitTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<TResource> _create;
    private readonly Action<TResource>? _dispose;
    private readonly Channel<IRequest> _queue;
    private readonly Thread _worker;
    private readonly string _name;
    private readonly object _sync = new();
    private readonly TimeSpan _callerWaitTimeout;

    private TResource? _resource;
    private bool _started;
    private bool _stopped;
    private volatile bool _workerAlive;
    private string? _currentWork;
    private int _queued;

    /// <param name="create">在 worker 线程上创建独占资源（仅一次）。</param>
    /// <param name="name">worker 线程名 / 诊断标识（如 <c>agent.db-single-writer</c>）。</param>
    /// <param name="dispose">停止时在 worker 线程上释放资源（可选）。</param>
    /// <param name="capacity">有界队列容量；0 表无界（默认）。有界时提交方可能短暂等待空位。</param>
    /// <param name="callerWaitTimeout">调用方等待上限（null=用 <see cref="DefaultCallerWaitTimeout"/>；<see cref="Timeout.InfiniteTimeSpan"/>=不限）。</param>
    public SingleWriterActor(Func<TResource> create, string name, Action<TResource>? dispose = null, int capacity = 0,
        TimeSpan? callerWaitTimeout = null)
    {
        _create = create ?? throw new ArgumentNullException(nameof(create));
        _dispose = dispose;
        _name = string.IsNullOrWhiteSpace(name) ? "single-writer" : name;
        _callerWaitTimeout = callerWaitTimeout ?? DefaultCallerWaitTimeout;
        _queue = capacity > 0
            ? Channel.CreateBounded<IRequest>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait })
            : Channel.CreateUnbounded<IRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false });
        _worker = new Thread(WorkerLoop) { Name = _name, IsBackground = true };
        SingleWriterProbeRegistry.Register(this);
    }

    /// <summary>是否已停止（Stop 生效或 worker 已退出）。</summary>
    public bool IsStopped
    {
        get { lock (_sync) { return _stopped; } }
    }

    /// <summary>actor 名（诊断/取证用）。</summary>
    public string Name => _name;

    /// <summary>调用方等待上限（<see cref="Timeout.InfiniteTimeSpan"/> = 不限）。</summary>
    public TimeSpan CallerWaitTimeout => _callerWaitTimeout;

    /// <summary>worker 当前正在执行的工作项标签（无则 null）。</summary>
    public string? CurrentWork => Volatile.Read(ref _currentWork);

    /// <summary>已入队未取出的工作项数。</summary>
    public int QueueDepth => Math.Max(0, Volatile.Read(ref _queued));

    /// <summary>worker 线程是否存活（false ⇒ 提交必然无人消费，必须拒绝而不是静默排队）。</summary>
    public bool IsWorkerAlive => _workerAlive;

    /// <summary>是否调用方即本 actor 的 worker 线程（据此自动内联重入）。</summary>
    public bool IsCurrentWorker => ReferenceEquals(Thread.CurrentThread, _worker);

    /// <summary>启动 worker（幂等）：在 worker 线程创建资源并开始 FIFO 消费。停用后再次 Start 为 no-op。</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_started || _stopped) return;
            _started = true;
        }
        // 启动意图先可见（否则紧随其后的第一次提交会被「worker 未存活」误拒）；线程启动失败则回滚。
        _workerAlive = true;
        try { _worker.Start(); }
        catch
        {
            _workerAlive = false;
            throw;
        }
    }

    /// <summary>同步提交执行：阻塞调用方直至 worker 完成（有界：<see cref="CallerWaitTimeout"/>）。worker 线程内联直接执行（不阻塞、不重入队列）。</summary>
    public T Execute<T>(Func<TResource, T> work, CancellationToken ct = default, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        ct.ThrowIfCancellationRequested();
        if (IsCurrentWorker) { EnsureResource(); return work(Resource); }
        return EnqueueAndWait(work, label ?? "sync-write", ct);
    }

    /// <summary>同步提交执行（void 体）。</summary>
    public void Execute(Action<TResource> work, CancellationToken ct = default, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        Execute<byte>(r => { work(r); return 0; }, ct, label);
    }

    /// <summary>异步提交执行：入队同步体并 await 完成（调用方不阻塞；入队的工作体仍在 worker 上同步跑；等待有界）。</summary>
    public Task<T> ExecuteAsync<T>(Func<TResource, T> work, CancellationToken ct = default, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsCurrentWorker)
        {
            try { EnsureResource(); ct.ThrowIfCancellationRequested(); return Task.FromResult(work(Resource)); }
            catch (Exception ex) { return Task.FromException<T>(ex); }
        }
        return EnqueueAndAwait(work, label ?? "async-write", ct);
    }

    /// <summary>异步提交执行（void 体）。</summary>
    public Task ExecuteAsync(Action<TResource> work, CancellationToken ct = default, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ExecuteAsync(r => { work(r); return 0; }, ct, label);
    }

    /// <summary>当前独占资源；仅应在 worker 线程（含内联重入）内访问，跨线程访问抛错。</summary>
    public TResource Resource
    {
        get
        {
            if (!IsCurrentWorker) throw new InvalidOperationException($"SingleWriterActor '{_name}': 资源只能由 worker 线程访问。");
            EnsureResource();
            return _resource!;
        }
    }

    private T EnqueueAndWait<T>(Func<TResource, T> body, string label, CancellationToken ct)
    {
        var req = new Request<T>(body, label, ct);
        if (!TryEnqueue(req, out var fault)) throw fault ?? new InvalidOperationException($"SingleWriterActor '{_name}' 未运行。");

        CancellationTokenRegistration cancelReg = default;
        if (ct.CanBeCanceled)
            cancelReg = ct.Register(static state => ((Request<T>)state!).Fail(new OperationCanceledException()), req);
        try
        {
            // 有界等待：worker 不返回时调用方必须能脱身（否则一次写卡住 = 整条命令链永久挂起）。
            if (!req.Completion.Wait(_callerWaitTimeout))
                throw new TimeoutException(WaitTimeoutMessage(label));
        }
        catch (AggregateException)
        {
            // 已结算（成功/失败/取消）：交由 GetResult 抛原始异常，不吞成 AggregateException。
        }
        finally
        {
            cancelReg.Dispose();
        }
        return req.Completion.GetAwaiter().GetResult();
    }

    private async Task<T> EnqueueAndAwait<T>(Func<TResource, T> body, string label, CancellationToken ct)
    {
        var req = new Request<T>(body, label, ct);
        if (!TryEnqueue(req, out var fault))
            throw fault ?? new InvalidOperationException($"SingleWriterActor '{_name}' 未运行。");

        try
        {
            // WaitAsync 同时承载「调用方取消」与「框架有界等待」两种收口。
            return await req.Completion.WaitAsync(_callerWaitTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(WaitTimeoutMessage(label));
        }
    }

    /// <summary>等待超时诊断（带「卡在哪一项」的结构事实：worker 存活/当前项/队列深度）。</summary>
    private string WaitTimeoutMessage(string label)
        => $"SingleWriterActor '{_name}' 写等待超时（{_callerWaitTimeout.TotalSeconds:0.#}s）：工作项={label}，" +
           $"worker存活={_workerAlive}，当前项={CurrentWork ?? "<无>"}，队列深度={QueueDepth}——" +
           $"写通道可能被上游长写/长事务占用，按 execution_failure 归类，不静默挂起。";

    private bool TryEnqueue(IRequest request, out Exception? fault)
    {
        lock (_sync)
        {
            if (!_started || _stopped)
            {
                fault = new InvalidOperationException($"SingleWriterActor '{_name}' 未启动或已停止。");
                return false;
            }
            // worker 已死但仍「看起来可用」是最危险的静默面：此时入队必然无人消费，必须 fail-fast。
            if (!_workerAlive)
            {
                fault = new InvalidOperationException(
                    $"SingleWriterActor '{_name}' worker 已退出（不可恢复）：拒绝提交以免静默挂起（工作项={request.Label}）。");
                return false;
            }
        }
        fault = null;
        if (!_queue.Writer.TryWrite(request))
        {
            fault = new InvalidOperationException($"SingleWriterActor '{_name}' 队列已满（深度={QueueDepth}）。");
            return false;
        }
        Interlocked.Increment(ref _queued);
        return true;
    }

    private void EnsureResource()
    {
        if (_resource is null) throw new InvalidOperationException($"SingleWriterActor '{_name}' 资源尚未就绪（可能未 Start 或启动失败）。");
    }

    private void WorkerLoop()
    {
        try
        {
            _resource = _create();
            var reader = _queue.Reader;
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out var item))
                {
                    Interlocked.Decrement(ref _queued);
                    if (IsStopRequested)
                    {
                        item.Fail(new OperationCanceledException($"SingleWriterActor '{_name}' 已停止：工作项未执行（防半写）。"));
                        DrainQuiet(reader, new OperationCanceledException($"SingleWriterActor '{_name}' 已停止：在途工作项未执行（防半写）。"));
                        return;
                    }

                    // 当前项先可见（卡死取证唯一能答「卡在哪一项」的字段）。
                    Volatile.Write(ref _currentWork, item.Label);
                    try { item.Run(_resource); }
                    finally { Volatile.Write(ref _currentWork, null); }
                }
            }
        }
        catch (Exception ex)
        {
            // worker 崩出（如 create 失败）：在途请求必须以失败收口——留下永不完成的等待即「静默挂起」。
            FailOutstanding(new InvalidOperationException(
                $"SingleWriterActor '{_name}' worker 异常退出（{ex.GetType().Name}: {ex.Message}）——在途工作项全部以失败收口，禁静默挂起。", ex));
        }
        finally
        {
            // 死亡可见化：此后任何提交都会被 TryEnqueue 拒绝（不再静默排队）。
            _workerAlive = false;
            Volatile.Write(ref _currentWork, null);
            lock (_sync)
            {
                if (_resource is not null)
                {
                    var r = _resource;
                    _resource = default;
                    try { _dispose?.Invoke(r); } catch { /* 释放失败静默，不向上抛 */ }
                }
            }
        }
    }

    private bool IsStopRequested
    {
        get { lock (_sync) { return _stopped; } }
    }

    private void DrainQuiet(ChannelReader<IRequest> reader, Exception reason)
    {
        // 停止期已入队但未执行的工作项：不执行（防半写），但必须让调用方以失败收口。
        while (reader.TryRead(out var pending))
        {
            Interlocked.Decrement(ref _queued);
            pending.Fail(reason);
        }
    }

    /// <summary>worker 异常崩出：队列中在工作项全部以失败收口（不是「丢弃」——丢弃会让调用方永久等待）。</summary>
    private void FailOutstanding(Exception error)
    {
        try
        {
            while (_queue.Reader.TryRead(out var pending))
            {
                Interlocked.Decrement(ref _queued);
                pending.Fail(error);
            }
        }
        catch { /* 清空失败不阻断退出（已停止的调用方仍受自身等待上限保护） */ }
    }

    /// <summary>优雅停止：拒绝新提交；已入队未执行项丢弃（防半写）。在途工作项跑完后释放资源并结束 worker 线程。</summary>
    public void Stop()
    {
        lock (_sync)
        {
            if (_stopped) return;
            _stopped = true;
        }
        // 完成写入端以唤醒 worker（在途跑完后见 IsStopRequested → DrainQuiet → 退出）；新提交已被 _stopped 拒绝。
        try { _queue.Writer.TryComplete(); }
        catch { /* 已 Complete 可忽略 */ }
    }

    public void Dispose() => Stop();
}

