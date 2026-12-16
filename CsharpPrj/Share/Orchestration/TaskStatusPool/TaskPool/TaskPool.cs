using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Share.TaskStatusPool.TaskPool
{
    /// <summary>
    /// 通用任务池（状态机 canonical 实现）。组合：
    /// <see cref="TaskStateMachine"/>（任务生命周期）+ <see cref="ITaskPoolPersistence{TItem}"/>（持久化镜像）
    /// + <see cref="TaskPauseHandle"/>（任务级暂停，TCS）+ <see cref="TaskPauseManager"/>（队列级全局暂停）+ SemaphoreSlim（并发闸门）。
    /// 写入（Enqueue/Payload 持久化）→ 激活标志（Active，与写入解耦）→ 唤醒消费循环；暂停为循环内非终止决策（Running ⇄ Paused）。
    /// 消费门仅采用「NotStarted 且 Active=true」的任务；休眠（Active=false）仅持久化不被消费，经 <see cref="SetActiveAsync"/> 翻转后唤醒。
    /// <para>触发架构（三层单一机制，**无时间窗节流**）：
    /// ① 事件驱动——写即唤醒（Enqueue/SetActive/回填/完成触发均写 <c>_signal</c>），非周期轮询；
    /// ② 信号合并——一次唤醒先排空全部待处理信号再 drain 一次，写风暴折叠为单次持久化查询；
    /// ③ 空闲兜底——<see cref="TaskPoolOptions.IdleReconcileIntervalMs"/> 超周期补跑（唯一节流点，防信号丢失睡死）。
    /// 任务启动不节流（写即激活即消费）：时间窗式全局限频与「写即激活」事件语义冲突，且其声称保护的持久化查询发生在门控之前，
    /// 且与①②③职责重叠（机制冗余），故已废除（见 options 说明）。</para>
    /// 与 Agent 无关（通用基础框架内自包含状态原语，不依赖 Modules.StateMachine / Share.StateManagement）。
    /// </summary>
    public sealed class TaskPool<TItem, TResult> : ITaskPool<TItem>, ITaskGroupPool<TItem>, IGroupCapacitySource
        where TItem : ITaskPoolItem
    {
        private readonly ITaskPoolPersistence<TItem> _persistence;
        private readonly TaskPoolHandler<TItem, TResult> _handler;
        private readonly ITaskPoolItemInitializer<TItem>? _initializer;
        private readonly ITaskOutcomePolicy<TResult>? _outcomePolicy;
        private readonly ITaskGroupDependencyProbe? _dependencyProbe;
        private readonly int _maxConcurrency;
        private readonly int _batchSize;
        private readonly int _heartbeatIntervalMs;
        private readonly TimeSpan _drainTimeout;
        private readonly TimeSpan _idleReconcile;
        private readonly int _capacityWaitMs;
        private readonly int _stopDrainTimeoutMs;
        private readonly int _groupMaxMembers;
        private readonly TaskGroupCompletion _groupDefaultCompletion;
        private readonly int _groupDefaultQuorum;
        private readonly bool _allowUnverifiedGroups;
        private readonly int _groupTimeoutMs;
        private readonly IGroupAuditSource? _groupAudit;
        private readonly IGroupStore? _groupStore;

        private readonly TaskStateStore _states = new();
        private readonly ConcurrentDictionary<string, TaskPauseHandle> _pauses = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, TaskPoolItemKind> _kinds = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _activeFlags = new(StringComparer.Ordinal);
        private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
        private readonly TaskPauseManager _pauseManager = new();
        private readonly SemaphoreSlim _gate;
        private readonly Channel<bool> _signal;
        private readonly ConcurrentDictionary<string, GroupState> _groups = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _taskGroup = new(StringComparer.Ordinal);
        // 失败重入队尝试账（有界；键 = TaskKey）。只在「可重试任务失败」路径读写。
        private readonly BoundedKeyLedger<int> _attempts = new();
        // 每任务完成等待（入队并等待）：等待位生命周期唯一实例，宿主 handler 经 Awaiters 提前兑现。
        private readonly TaskAwaiterRegistry<TResult> _awaiters = new();
        private int _slotSeq;

        private readonly object _lock = new();
        private CancellationTokenSource? _loopCts;
        private Task? _consumer;
        private Timer? _reconcileTimer;
        private volatile bool _started;
        private volatile bool _stopping;
        private bool _disposed;

        /// <summary>任务状态变更（写即触发观测）。</summary>
        public event EventHandler<TaskPoolStateChangedEventArgs>? TaskStateChanged;

        /// <summary>消费循环单次 drain 失败事件（诊断）：记录后消费循环自愈续跑（不退出），宿主可订阅取证根因。</summary>
        public event EventHandler<Exception>? DrainFault;

        /// <summary>消费循环阶段观测（诊断）：每次 drain 的结束（耗时/待办数/启动键/故障原因）。
        /// 用于把「已入队却长时间未启动」判定为「drain 被阻塞（耗时长）」vs「拉取为空（pending=0）」——任务池不再是不透明黑盒。</summary>
        public event EventHandler<TaskPoolConsumptionEventArgs>? ConsumptionObserved;

        public TaskPool(
            ITaskPoolPersistence<TItem> persistence,
            TaskPoolHandler<TItem, TResult> handler,
            TaskPoolOptions? options = null,
            ITaskPoolItemInitializer<TItem>? initializer = null,
            ITaskOutcomePolicy<TResult>? outcomePolicy = null,
            ITaskGroupDependencyProbe? dependencyProbe = null,
            IGroupAuditSource? groupAudit = null,
            IGroupStore? groupStore = null)
        {
            _persistence = PortGuard.Required(persistence, nameof(persistence));
            _handler = PortGuard.Required(handler, nameof(handler));
            _initializer = initializer;
            _outcomePolicy = outcomePolicy;
            _dependencyProbe = dependencyProbe;
            _groupAudit = groupAudit;
            _groupStore = groupStore;
            options ??= new TaskPoolOptions();
            _maxConcurrency = Math.Clamp(options.MaxConcurrency, 1, 32);
            _batchSize = Math.Max(1, options.BatchSize);
            _heartbeatIntervalMs = Math.Max(0, options.HeartbeatIntervalMs);
            _drainTimeout = TimeSpan.FromMilliseconds(Math.Max(0, options.DrainTimeoutMs));
            _idleReconcile = TimeSpan.FromMilliseconds(Math.Max(0, options.IdleReconcileIntervalMs));
            _capacityWaitMs = Math.Max(0, options.CapacityWaitMs);
            _stopDrainTimeoutMs = Math.Max(0, options.StopDrainTimeoutMs);
            var groupPolicy = options.Group ?? new GroupPolicy();
            _groupMaxMembers = Math.Clamp(groupPolicy.MaxMembers, 1, 32);
            _groupDefaultCompletion = groupPolicy.DefaultCompletion;
            _groupDefaultQuorum = Math.Max(0, groupPolicy.DefaultQuorum);
            _allowUnverifiedGroups = groupPolicy.AllowUnverifiedGroups;
            _groupTimeoutMs = Math.Max(0, groupPolicy.GroupTimeoutMs);
            _gate = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);
            _signal = Channel.CreateUnbounded<bool>(new UnboundedChannelOptions { SingleReader = true });
        }

        /// <inheritdoc />
        public int MaxConcurrency => _maxConcurrency;

        /// <inheritdoc />
        public int AvailableSlots => _gate.CurrentCount;

        /// <summary>任务完成等待者注册表（入队并等待的唯一兑现/失败出口）。</summary>
        public TaskAwaiterRegistry<TResult> Awaiters => _awaiters;

        /// <summary>在途等待者数量（诊断：不随时间无界增长）。</summary>
        public int PendingAwaiters => _awaiters.Count;

        // ---- 生命周期 ----

        public void Start(CancellationToken ct = default)
        {
            lock (_lock)
            {
                if (_disposed) throw new ObjectDisposedException(GetType().Name);
                if (_started) return;
                // StopAsync 为销毁式（信号通道已完成）：再次 Start 只会得到「立即退出」的假运行，必须 fail-fast。
                if (_signal.Reader.Completion.IsCompleted)
                    throw new InvalidOperationException("任务池已停止（StopAsync 为销毁式），不可重新启动。");

                _started = true;
                var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _loopCts = loopCts;
                // 空闲兜底：定时把 tick 写入**同一唤醒通道**（而非旁路 Task.WhenAny+Task.Delay）——
                // 保证「单一读者、始终恰有一个挂起读」，消除放弃挂起读/每次迭代分配定时器的语义歧义。
                if (_idleReconcile > TimeSpan.Zero)
                    _reconcileTimer = new Timer(_ => _signal.Writer.TryWrite(true), null, _idleReconcile, _idleReconcile);
                _consumer = Task.Run(() => ConsumeLoopAsync(loopCts.Token));
            }
        }

        public async Task StopAsync()
        {
            CancellationTokenSource? cts;
            Task? consumer;
            Timer? timer;
            lock (_lock)
            {
                if (!_started) return;
                _started = false;
                _stopping = true;
                cts = _loopCts;
                _loopCts = null;
                consumer = _consumer;
                _consumer = null;
                timer = _reconcileTimer;
                _reconcileTimer = null;
            }

            timer?.Dispose();
            _signal.Writer.TryComplete();

            // 优雅停机第一步：不再派发新 worker，给在途 worker 有界自然收尾窗口（任务在此窗口内完成输出+终态提交）。
            var budget = _capacityWaitMs > 0 ? _capacityWaitMs : 5_000;
            var drainBudget = _stopDrainTimeoutMs > 0 ? _stopDrainTimeoutMs : budget;
            if (consumer is not null)
            {
                try
                {
                    await consumer.WaitAsync(TimeSpan.FromMilliseconds(drainBudget)).ConfigureAwait(false);
                }
                catch (TimeoutException) { /* 进入强制取消阶段 */ }
                catch { }
            }

            // 仍未退出：取消剩余在途 worker；worker 的取消/异常路径会写终态（终态写不依赖已取消令牌）。
            if (consumer is not null && !consumer.IsCompleted)
            {
                try { cts?.Cancel(); } catch { }
                try
                {
                    await consumer.WaitAsync(TimeSpan.FromMilliseconds(budget)).ConfigureAwait(false);
                }
                catch (TimeoutException ex)
                {
                    // 有界停机：未在预算内退出可见化（不静默丢弃）。
                    DrainFault?.Invoke(this, new TimeoutException(
                        $"TaskPool.StopAsync 有界等待超时（{budget}ms）：仍有 worker 未退出。", ex));
                }
                catch { }
            }
            cts?.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
            }

            await StopAsync().ConfigureAwait(false);
            _gate.Dispose();
            _pauseManager.ResumeGlobalPause();
        }

        // ---- 入队 / 激活 ----

        /// <summary>翻转任务激活标志（激活与写入解耦）：读取持久化快照 → 改 <see cref="IActivatableTaskPoolItem.Active"/> → 写回 PayloadJson。
        /// 仅当条目实现 <see cref="IActivatableTaskPoolItem"/> 才支持（否则返回 false）。激活（置 true）时唤醒消费循环，使
        /// 休眠任务（NotStarted 且此前 Active=false）重新可出队；置 false（休眠）仅持久化、不唤醒。</summary>
        public async Task<bool> SetActiveAsync(string taskKey, bool active, CancellationToken ct = default)
        {
            var item = await _persistence.GetAsync(taskKey, ct).ConfigureAwait(false);
            if (item is not IActivatableTaskPoolItem activatable) return false;
            activatable.Active = active;
            _activeFlags[taskKey] = active;
            await _persistence.UpdatePayloadAsync(taskKey, item, ct).ConfigureAwait(false);
            if (active) await _signal.Writer.WriteAsync(true, ct).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// 遗忘任务状态槽（载体行已删除时调用）：在途（Running/Paused）拒绝遗忘并返回 false；
        /// 否则移除内存状态/激活标记/暂停句柄/重试账，使后续查询按「不存在」而非旧终态回答。
        /// </summary>
        public bool TryForget(string taskKey)
        {
            if (string.IsNullOrWhiteSpace(taskKey)) return false;
            var key = taskKey.Trim();
            lock (_lock)
            {
                if (_inFlight.Contains(key)) return false;
            }

            var state = _states.Get(key);
            if (state is not null && TaskStatusSemantics.IsInFlight(state.CurrentState))
                return false;

            _pauses.TryRemove(key, out _);
            _activeFlags.TryRemove(key, out _);
            _kinds.TryRemove(key, out _);
            _attempts.Remove(key);
            return _states.Remove(key);
        }

        /// <summary>
        /// 直写路径的内存对齐：把绕过消费循环的持久化状态写（WriteStatus / 休眠扫描）同步到内存状态机，
        /// 避免 GetStatusAsync 以旧内存态压过持久化事实。在途/暂停任务由状态机权威，拒绝直写覆盖。
        /// </summary>
        public bool AlignState(string taskKey, TaskExecutionStatus status)
        {
            if (string.IsNullOrWhiteSpace(taskKey)) return false;
            var key = taskKey.Trim();
            var state = _states.GetOrCreate(key);
            if (state.CurrentState == status) return true;
            if (IsInFlight(key) || state.CurrentState == TaskExecutionStatus.Paused) return false;

            if (!state.TryTransitionTo(status, _ => true)) return false;
            if (TaskStatusSemantics.IsTerminal(status)) _activeFlags[key] = false;
            return true;
        }

        /// <summary>删除任务（单点）：在途拒绝删除（先取消）；命中删除后同步遗忘内存态，避免旧终态继续作答。</summary>
        public async Task<bool> DeleteAsync(string taskKey, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(taskKey)) return false;
            var key = taskKey.Trim();
            if (IsInFlight(key)) return false;

            var deleted = await _persistence.DeleteAsync(key, ct).ConfigureAwait(false);
            if (deleted) TryForget(key);
            return deleted;
        }

        public async Task<long> EnqueueAsync(TItem item, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (string.IsNullOrWhiteSpace(item.TaskKey))
                throw new ArgumentException("TaskKey cannot be empty", nameof(item));

            // U3：唯一入队初始化点（播种/视图镜像等宿主语义）；异常即 fail-fast，不落库。
            _initializer?.Initialize(item);

            _kinds[item.TaskKey] = item.Kind;
            _activeFlags[item.TaskKey] = item is IActivatableTaskPoolItem activatable ? activatable.Active : true;
            // 可重跑语义：重新入队时，仅当内存态为终态/幽灵态（Completed/Faulted/Cancelled）才重置为 NotStarted；
            // 否则 GetOrCreate 返回旧终态会导致任务不再出队（清理后重跑同 taskKey 失效）。在途（Running/Paused）由上层守卫拦截，不在此重置。
            // 必须在持久化落行之前复位：落行后消费循环可能立即取走并完成，事后再写内存态会把 Completed 覆盖回 NotStarted。
            var state = _states.GetOrCreate(item.TaskKey);
            var cur = state.CurrentState;
            if (TaskStatusSemantics.IsTerminal(cur))
            {
                state.TryTransitionTo(TaskExecutionStatus.NotStarted, _ => true);
            }
            var id = await _persistence.EnqueueAsync(item, ct).ConfigureAwait(false);
            await _signal.Writer.WriteAsync(true, ct).ConfigureAwait(false);
            // 状态迁移真值：from 取复位前真实内存态（消除恒 NotStarted→NotStarted 的日志失真——取消/完成后重跑可见 Cancelled/Completed→NotStarted）。
            Emit(item.TaskKey, cur, TaskExecutionStatus.NotStarted, "enqueued");
            return id;
        }

        /// <summary>
        /// 入队并等待（等待位生命周期单点）：先登记等待位，再执行宿主入队钩子；成功/失败由 handler 经
        /// <see cref="Awaiters"/> 兑现（handler 先兑现 = 失败优先于副作用），池内兜底兑现兜住未提前兑现的宿主。
        /// </summary>
        public async Task<TResult> EnqueueAndWaitAsync(
            string taskKey, Func<CancellationToken, Task<long>> enqueue, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(enqueue);
            if (string.IsNullOrWhiteSpace(taskKey))
                throw new ArgumentException("TaskKey cannot be empty", nameof(taskKey));

            // 同键并发等待 = 调用方误用：显式失败（不覆盖先到者 TCS，避免永久等待）。
            if (!_awaiters.TryRegister(taskKey, out var completion))
                throw new InvalidOperationException(
                    $"任务 {taskKey} 已有一个等待中的 EnqueueAndWaitAsync；同一 taskKey 不支持并发等待。");

            try
            {
                await enqueue(ct).ConfigureAwait(false);
            }
            catch
            {
                // 入队失败：释放等待位（此时处理体尚未启动）。
                _awaiters.Remove(taskKey);
                throw;
            }

            try
            {
                return await completion!.WaitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // 取消 / 超时 / 失败：释放等待位（任务仍可能在池内继续执行，此时不再回投结果）。
                _awaiters.Remove(taskKey);
                throw;
            }
        }

        /// <summary>入队并等待（条目版）：入队动作 = <see cref="EnqueueAsync(TItem,CancellationToken)"/>。</summary>
        public Task<TResult> EnqueueAndWaitAsync(TItem item, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(item);
            return EnqueueAndWaitAsync(item.TaskKey, token => EnqueueAsync(item, token), ct);
        }

        // ---- 暂停 / 恢复 / 取消（双源收敛：Loop 主动 + External 强制）----

        public async Task PauseAsync(string taskKey, string? source = null, string? reason = null, CancellationToken ct = default)
        {
            var state = _states.GetOrCreate(taskKey);
            bool isInFlight;
            lock (_lock) isInFlight = _inFlight.Contains(taskKey);

            if (isInFlight && state.CurrentState == TaskExecutionStatus.Running)
            {
                if (state.TryPause())
                {
                    _pauses.GetOrAdd(taskKey, _ => new TaskPauseHandle()).Pause();
                    await _persistence.UpdateStatusAsync(taskKey, TaskExecutionStatus.Running, TaskExecutionStatus.Paused, ct).ConfigureAwait(false);
                    Emit(taskKey, TaskExecutionStatus.Running, TaskExecutionStatus.Paused, reason ?? "paused");
                }
            }
            else if (state.CurrentState == TaskExecutionStatus.NotStarted)
            {
                if (state.TryTransitionTo(TaskExecutionStatus.Paused, s => s == TaskExecutionStatus.NotStarted))
                {
                    await _persistence.UpdateStatusAsync(taskKey, TaskExecutionStatus.NotStarted, TaskExecutionStatus.Paused, ct).ConfigureAwait(false);
                    Emit(taskKey, TaskExecutionStatus.NotStarted, TaskExecutionStatus.Paused, reason ?? "paused");
                }
            }
        }

        public async Task ResumeAsync(string taskKey, CancellationToken ct = default)
        {
            var state = _states.GetOrCreate(taskKey);
            if (state.CurrentState != TaskExecutionStatus.Paused) return;

            // 只有「本进程内确实有在途处理体」的暂停才回到 Running；否则回到 NotStarted 重新出队。
            // 重启回填（ProcessPendingAsync）产生的是持久化 Paused 行，本进程没有处理体，不能复活成无人执行的 Running。
            if (IsInFlight(taskKey) && _pauses.TryGetValue(taskKey, out var handle) && handle.IsPaused)
            {
                if (state.TryResume())
                {
                    await _persistence.UpdateStatusAsync(taskKey, TaskExecutionStatus.Paused, TaskExecutionStatus.Running, ct).ConfigureAwait(false);
                    Emit(taskKey, TaskExecutionStatus.Paused, TaskExecutionStatus.Running, "resumed");
                    handle.Resume(); // 状态与持久化恢复后再唤醒，避免处理体完成时仍见 Paused
                }
            }
            else if (state.TryTransitionTo(TaskExecutionStatus.NotStarted, s => s == TaskExecutionStatus.Paused))
            {
                _pauses.TryRemove(taskKey, out _);
                await _persistence.UpdateStatusAsync(taskKey, TaskExecutionStatus.Paused, TaskExecutionStatus.NotStarted, ct).ConfigureAwait(false);
                Emit(taskKey, TaskExecutionStatus.Paused, TaskExecutionStatus.NotStarted, "resumed");
                await _signal.Writer.WriteAsync(true, ct).ConfigureAwait(false); // 重新可出队
            }
        }

        public async Task CancelAsync(string taskKey, CancellationToken ct = default)
        {
            var state = _states.GetOrCreate(taskKey);
            var from = state.CurrentState;
            if (TaskStatusSemantics.IsTerminal(from))
                return;

            if (from == TaskExecutionStatus.Running && _pauses.TryGetValue(taskKey, out var h) && h.IsPaused)
                h.Resume(); // 释放挂起，交由上游取消

            if (state.TryCancel())
            {
                var actual = await TerminalizeAsync(taskKey, from, TaskExecutionStatus.Cancelled, ct).ConfigureAwait(false);
                Emit(taskKey, from, actual, actual == TaskExecutionStatus.Cancelled ? "cancelled" : "terminal_conflict");
            }
        }

        // ---- 全局暂停 / 恢复 ----

        public async Task<int> PauseAllAsync(CancellationToken ct = default)
        {
            // 先关派发闸：暂停期间新信号不派发新任务（在途由任务级暂停句柄挂起）。
            _pauseManager.RequestGlobalPause();
            int count = 0;
            foreach (var id in _states.GetAllIds())
            {
                var state = _states.Get(id);
                if (state is null) continue;
                var from = state.CurrentState;
                if (from == TaskExecutionStatus.Running)
                {
                    _pauses.GetOrAdd(id, _ => new TaskPauseHandle()).Pause();
                    if (state.TryPause())
                    {
                        await _persistence.UpdateStatusAsync(id, TaskExecutionStatus.Running, TaskExecutionStatus.Paused, ct).ConfigureAwait(false);
                        Emit(id, TaskExecutionStatus.Running, TaskExecutionStatus.Paused, "paused-all");
                        count++;
                    }
                }
                else if (from == TaskExecutionStatus.NotStarted
                        && state.TryTransitionTo(TaskExecutionStatus.Paused, s => s == TaskExecutionStatus.NotStarted))
                {
                    await _persistence.UpdateStatusAsync(id, TaskExecutionStatus.NotStarted, TaskExecutionStatus.Paused, ct).ConfigureAwait(false);
                    Emit(id, TaskExecutionStatus.NotStarted, TaskExecutionStatus.Paused, "paused-all");
                    count++;
                }
            }
            return count;
        }

        public async Task<int> ResumeAllAsync(CancellationToken ct = default)
        {
            // 开派发闸：唤醒被全局暂停挡在 drain 前的 worker。
            _pauseManager.ResumeGlobalPause();
            int count = 0;
            foreach (var id in _states.GetAllIds())
            {
                var state = _states.Get(id);
                if (state is null || state.CurrentState != TaskExecutionStatus.Paused) continue;

                if (IsInFlight(id) && _pauses.TryGetValue(id, out var handle) && handle.IsPaused)
                {
                    if (state.TryResume())
                    {
                        await _persistence.UpdateStatusAsync(id, TaskExecutionStatus.Paused, TaskExecutionStatus.Running, ct).ConfigureAwait(false);
                        Emit(id, TaskExecutionStatus.Paused, TaskExecutionStatus.Running, "resumed-all");
                        count++;
                        handle.Resume(); // 状态与持久化恢复后再唤醒，避免处理体完成时仍见 Paused
                    }
                }
                else if (state.TryTransitionTo(TaskExecutionStatus.NotStarted, s => s == TaskExecutionStatus.Paused))
                {
                    _pauses.TryRemove(id, out _);
                    await _persistence.UpdateStatusAsync(id, TaskExecutionStatus.Paused, TaskExecutionStatus.NotStarted, ct).ConfigureAwait(false);
                    Emit(id, TaskExecutionStatus.Paused, TaskExecutionStatus.NotStarted, "resumed-all");
                    count++;
                }
            }
            if (count > 0)
                await _signal.Writer.WriteAsync(true, ct).ConfigureAwait(false);
            return count;
        }

        // ---- 查询 / 合作式挂起 ----

        public Task<TaskExecutionStatus> GetStatusAsync(string taskKey, CancellationToken ct = default)
        {
            var state = _states.Get(taskKey);
            return Task.FromResult(state?.CurrentState ?? TaskExecutionStatus.NotStarted);
        }

        public Task WaitIfPausedAsync(string taskKey, CancellationToken ct = default)
        {
            if (_pauses.TryGetValue(taskKey, out var handle) && handle.IsPaused)
                return handle.WaitIfPausedAsync(ct);
            return Task.CompletedTask;
        }

        /// <summary>本进程内是否存在该任务的在途处理体（Paused 恢复分支的判据）。</summary>
        private bool IsInFlight(string taskKey)
        {
            lock (_lock) return _inFlight.Contains(taskKey);
        }

        // ---- 回填（重启续跑 / 手动驱动）----

        public async Task<int> ProcessPendingAsync(CancellationToken ct = default)
        {
            // 未结算（进程内已死的 Running 行）→ Paused，**不再**无条件回 NotStarted 重跑：
            // 「上次在途」与「可重跑」是两种事实，自动重跑的语义等价于把停机当失败重试（不可归因）。
            // 显式 resume（ResumeAsync / ResumeAllAsync）才回 NotStarted。
            var running = await _persistence.ListAsync(TaskExecutionStatus.Running, int.MaxValue, ct).ConfigureAwait(false);
            foreach (var item in running)
            {
                var state = _states.GetOrCreate(item.TaskKey);
                state.TryTransitionTo(TaskExecutionStatus.Paused,
                    s => s is TaskExecutionStatus.Running or TaskExecutionStatus.NotStarted);
                await _persistence.UpdateStatusAsync(item.TaskKey, TaskExecutionStatus.Running, TaskExecutionStatus.Paused, ct).ConfigureAwait(false);
                Emit(item.TaskKey, TaskExecutionStatus.Running, TaskExecutionStatus.Paused, "interrupted");
            }

            var paused = await _persistence.ListAsync(TaskExecutionStatus.Paused, int.MaxValue, ct).ConfigureAwait(false);
            foreach (var item in paused)
            {
                var state = _states.GetOrCreate(item.TaskKey);
                if (state.CurrentState == TaskExecutionStatus.NotStarted)
                    state.TryTransitionTo(TaskExecutionStatus.Paused, s => s == TaskExecutionStatus.NotStarted);
                // 不创建暂停句柄：本进程没有该任务的在途处理体，句柄会让 Resume 走 Paused→Running 分支，
                // 把任务卡成「Running 但无人执行」。恢复时应回到 NotStarted 重新出队。
            }

            // 事件驱动重启：一个信号即驱动整条消费链（每个完成触发取下一个），无需一次性 drain 空。
            _signal.Writer.TryWrite(true);
            return (await _persistence.ListAsync(TaskExecutionStatus.NotStarted, int.MaxValue, ct).ConfigureAwait(false)).Count;
        }

        // ---- 内部 ----

        private async Task ConsumeLoopAsync(CancellationToken ct)
        {
            // supervisor：唯一信号读者；worker 只从持久化取件，不读通道（保持 SingleReader 语义）。
            var workers = new List<Task>();
            try
            {
                while (await WaitSignalAsync(ct).ConfigureAwait(false))
                {
                    while (_signal.Reader.TryRead(out _)) { }

                    workers.RemoveAll(static t => t.IsCompleted);
                    while (!_stopping && !ct.IsCancellationRequested && workers.Count < _maxConcurrency)
                    {
                        var slot = (int)((uint)Interlocked.Increment(ref _slotSeq) % (uint)_maxConcurrency);
                        workers.Add(Task.Run(() => RunWorkerAsync(slot, ct), CancellationToken.None));
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                DrainFault?.Invoke(this, ex);
            }
            finally
            {
                // 优雅停机：有界等待由 StopAsync 施加；此处确保 worker 全部收尾。
                try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { }
            }
        }

        /// <summary>等待唤醒：单一唤醒通道（事件信号 + 空闲兜底 tick 同源写入），返回 false = 通道已完成（应退出循环）。
        /// 空闲兜底不再经 <c>Task.WhenAny(Task.Delay)</c>（会放弃挂起读、每次迭代分配定时器），而由 <see cref="Start"/> 的定时器写入本通道。</summary>
        private async Task<bool> WaitSignalAsync(CancellationToken ct)
            => await _signal.Reader.WaitToReadAsync(ct).ConfigureAwait(false);

        private async Task RunWorkerAsync(int slot, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            var skipped = 0;
            var skippedRows = new List<(string TaskKey, TaskExecutionStatus MemoryState)>();
            TItem? item = default;
            var pendingCount = 0;
            var acquired = false;

            try
            {
                // 队列级全局暂停（TCS 反应式）：暂停只挡派发，在途自然跑完。
                // 队列级全局暂停（TCS 反应式）：暂停只挡派发，在途自然跑完。
                // 不套 DrainAsync：drain 超时只约束持久化 await，不能把「人为暂停」误判成存储卡死。
                await _pauseManager.WaitForResumeAsync(ct).ConfigureAwait(false);

                // C4：容量门先于取件/置 Running——不得出现「持久化 Running 但 handler 未进入」的假状态。
                acquired = await AcquireCapacityAsync(ct).ConfigureAwait(false);
                if (!acquired)
                {
                    sw.Stop();
                    ConsumptionObserved?.Invoke(this, new TaskPoolConsumptionEventArgs(
                        TaskPoolConsumptionPhase.DrainFault, sw.ElapsedMilliseconds, 0, null,
                        $"capacity-wait-timeout({_capacityWaitMs}ms)", slot: slot));
                    return;
                }

                var pending = await DrainAsync(t => _persistence.ListAsync(TaskExecutionStatus.NotStarted, _batchSize, t), ct).ConfigureAwait(false);
                pendingCount = pending.Count;
                var usable = pending.Where(IsActive).ToList();
                if (usable.Count > 0)
                {
                    foreach (var candidate in usable.OrderByDescending(p => p.Priority))
                    {
                        var candidateState = _states.GetOrCreate(candidate.TaskKey);
                        if (candidateState.CurrentState != TaskExecutionStatus.NotStarted)
                        {
                            skipped++;
                            skippedRows.Add((candidate.TaskKey, candidateState.CurrentState));
                            await ReconcileStaleRowAsync(candidate.TaskKey, candidateState.CurrentState, ct).ConfigureAwait(false);
                            continue;
                        }
                        if (!candidateState.TryStart())
                        {
                            skipped++;
                            continue;
                        }
                        item = candidate;
                        break;
                    }
                }

                if (item is null)
                {
                    sw.Stop();
                    ConsumptionObserved?.Invoke(this, new TaskPoolConsumptionEventArgs(
                        TaskPoolConsumptionPhase.DrainEnd, sw.ElapsedMilliseconds, pendingCount, null,
                        skipped: skipped, skippedRows: skippedRows, slot: slot));
                    return;
                }

                var key = item.TaskKey;
                _kinds[key] = item.Kind;
                _activeFlags[key] = item is IActivatableTaskPoolItem activatable ? activatable.Active : true;

                await DrainAsync(t => _persistence.UpdateStatusAsync(key, TaskExecutionStatus.NotStarted, TaskExecutionStatus.Running, t), ct).ConfigureAwait(false);
                lock (_lock) _inFlight.Add(key);
                Emit(key, TaskExecutionStatus.NotStarted, TaskExecutionStatus.Running, "started");

                using var hbCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var heartbeat = HeartbeatLoopAsync(key, hbCts.Token);
                var groupKey = _taskGroup.TryGetValue(key, out var g) ? g : null;
                var previousGroup = TaskGroupScope.CurrentGroupKey;
                if (groupKey is not null) TaskGroupScope.CurrentGroupKey = groupKey;
                try
                {
                    var result = await _handler(item, key, ct).ConfigureAwait(false);
                    var st = _states.Get(key);
                    var target = (_outcomePolicy ?? AlwaysCompletePolicy<TResult>.Instance).ToStatus(result);
                    if (target == TaskExecutionStatus.Completed
                        && st is { CurrentState: TaskExecutionStatus.Running }
                        && st.TryComplete())
                    {
                        _attempts.Remove(key); // 成功即清尝试账（同一键的后续执行从头计）
                        var actual = await TerminalizeAsync(key, TaskExecutionStatus.Running, TaskExecutionStatus.Completed, ct).ConfigureAwait(false);
                        Emit(key, TaskExecutionStatus.Running, actual,
                            actual == TaskExecutionStatus.Completed ? "completed" : "terminal_conflict");
                    }
                    else if (target == TaskExecutionStatus.Faulted
                        && st is not null && st.TryFault())
                    {
                        var actual = await TerminalizeAsync(key, TaskExecutionStatus.Running, TaskExecutionStatus.Faulted, ct).ConfigureAwait(false);
                        Emit(key, TaskExecutionStatus.Running, actual,
                            actual == TaskExecutionStatus.Faulted ? "faulted_by_outcome" : "terminal_conflict");
                    }
                    else if (target is not (TaskExecutionStatus.Completed or TaskExecutionStatus.Faulted))
                    {
                        throw new ArgumentOutOfRangeException("outcomePolicy", target,
                            "任务终态策略只允许 Completed / Faulted。");
                    }

                    // 终态持久化完成后再兑现直跑等待方：调用方/查询方看到结果时任务行已是终态。
                    _awaiters.Complete(key, result);
                }
                catch (OperationCanceledException ex)
                {
                    var st = _states.Get(key);
                    if (st is not null && st.TryCancel())
                    {
                        var actual = await TerminalizeAsync(key, TaskExecutionStatus.Running, TaskExecutionStatus.Cancelled, ct).ConfigureAwait(false);
                        Emit(key, TaskExecutionStatus.Running, actual,
                            actual == TaskExecutionStatus.Cancelled ? "cancelled" : "terminal_conflict");
                    }
                    _awaiters.Fail(key, ex);
                }
                catch (Exception ex)
                {
                    // 失败裁决：先看「可重试任务的上限」，用尽才落终态（AX-ZR：重试须显式上限，禁无限重派）。
                    var st = _states.Get(key);
                    var requeued = false;
                    if (st is not null && item is ITaskRetryableTaskPoolItem retryable)
                    {
                        var attempt = _attempts.TryGet(key, out var recorded) ? recorded : 0;
                        if (attempt < Math.Max(0, retryable.MaxRetries))
                        {
                            try
                            {
                                // 内存重入队必须与持久化迁移同成同败：CAS 未命中即回落终态，禁「内存 NotStarted / 持久化 Running」半态。
                                var moved = await _persistence.UpdateStatusAsync(key, TaskExecutionStatus.Running, TaskExecutionStatus.NotStarted, ct).ConfigureAwait(false);
                                if (moved && st.TryRequeue())
                                {
                                    _attempts.Set(key, attempt + 1);
                                    Emit(key, TaskExecutionStatus.Running, TaskExecutionStatus.NotStarted, "requeued");
                                    requeued = true;
                                }
                            }
                            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                            catch { /* 写回失败 ⇒ 收敛为终态（不留半态） */ }
                        }
                    }

                    if (!requeued && st is not null && st.TryFault())
                    {
                        _attempts.Remove(key);
                        var actual = await TerminalizeAsync(key, TaskExecutionStatus.Running, TaskExecutionStatus.Faulted, ct).ConfigureAwait(false);
                        Emit(key, TaskExecutionStatus.Running, actual,
                            actual == TaskExecutionStatus.Faulted ? "faulted" : "terminal_conflict");
                    }
                    _awaiters.Fail(key, ex);
                }
                finally
                {
                    TaskGroupScope.CurrentGroupKey = previousGroup;
                    hbCts.Cancel();
                    // 心跳纯观测：不得在消费关键路径 await；只观测异常。
                    _ = heartbeat.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                }

                sw.Stop();
                ConsumptionObserved?.Invoke(this, new TaskPoolConsumptionEventArgs(
                    TaskPoolConsumptionPhase.DrainEnd, sw.ElapsedMilliseconds, pendingCount, key,
                    skipped: skipped, skippedRows: skippedRows, slot: slot, executionId: key));
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                // 停机取消：不记为故障；未提前兑现的等待方收到取消。
                if (item is not null) _awaiters.Fail(item.TaskKey, ex);
            }
            catch (Exception ex)
            {
                if (item is not null) _awaiters.Fail(item.TaskKey, ex);
                sw.Stop();
                ConsumptionObserved?.Invoke(this, new TaskPoolConsumptionEventArgs(
                    TaskPoolConsumptionPhase.DrainFault, sw.ElapsedMilliseconds, pendingCount, item?.TaskKey,
                    $"{ex.GetType().Name}: {ex.Message}", slot: slot));
                DrainFault?.Invoke(this, ex);
            }
            finally
            {
                if (item is not null)
                {
                    lock (_lock) _inFlight.Remove(item.TaskKey);
                    TriggerNext();
                }
                if (acquired)
                {
                    try { _gate.Release(); }
                    catch (ObjectDisposedException) { /* 停机超时后池已释放：worker 收尾不再抛 */ }
                }
            }
        }

        /// <summary>容量门（有界等待）：超时可见化并返回 false（不无限等，也不先置 Running）。</summary>
        private async Task<bool> AcquireCapacityAsync(CancellationToken ct)
        {
            if (_capacityWaitMs <= 0)
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                return true;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_capacityWaitMs);
            try
            {
                await _gate.WaitAsync(cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
        }

        /// <summary>陈旧/毒化行对齐：持久化行仍处可消费态（NotStarted ∧ Active）但内存态已非 NotStarted 时，
        /// 把持久化状态对齐到内存真态（内存态为权威：由同一状态机写入），使该行不再被 ListAsync 命中 → 一次性消除毒化源、终止自旋。
        /// 对齐失败不抛（不翻转消费循环）：本轮不再自旋重试，下一轮信号/空闲兜底再试。</summary>
        private async Task ReconcileStaleRowAsync(string taskKey, TaskExecutionStatus actual, CancellationToken ct)
        {
            try
            {
                await _persistence.UpdateStatusAsync(taskKey, TaskExecutionStatus.NotStarted, actual, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 对齐属可恢复的收敛动作：失败留给下一轮，绝不在本轮自旋 */ }
        }

        private void TriggerNext() => _signal.Writer.TryWrite(true);

        /// <summary>对 drain 读/写侧 await 施加有界等待（配置 <see cref="TaskPoolOptions.DrainTimeoutMs"/> &gt; 0 时生效）：
        /// 卡死（异步互斥/DB 读锁等）到点抛 <see cref="TimeoutException"/> 而非无限等待，由消费循环自愈续跑。
        /// 未配置（=0）时完全透传原调用（向后兼容）。</summary>
        private async Task DrainAsync(Func<CancellationToken, Task> op, CancellationToken ct)
        {
            if (_drainTimeout <= TimeSpan.Zero) { await op(ct).ConfigureAwait(false); return; }
            using var tct = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tct.CancelAfter(_drainTimeout);
            try { await op(tct.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"TaskPool drain 操作等待超时（{_drainTimeout.TotalMilliseconds}ms）");
            }
        }

        /// <summary>同上，带返回值的变体。</summary>
        private async Task<T> DrainAsync<T>(Func<CancellationToken, Task<T>> op, CancellationToken ct)
        {
            if (_drainTimeout <= TimeSpan.Zero) return await op(ct).ConfigureAwait(false);
            using var tct = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tct.CancelAfter(_drainTimeout);
            try { return await op(tct.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"TaskPool drain 操作等待超时（{_drainTimeout.TotalMilliseconds}ms）");
            }
        }

        /// <summary>终态单点（收敛点）：状态迁移 + 退出消费集（<see cref="IActivatableTaskPoolItem.Active"/>=false）一次完成。
        /// <para>终态任务不得再带 Active=true：否则重启回填 / 毒化对齐会把已终结的任务重新当作可消费候选
        /// （现场成员任务「Running/round=0 且 active=true」的成因之一）。</para>
        /// <para>B3b 修复：对快照驱动条目（<see cref="IStatusAwareTaskPoolItem"/>），载荷内 Status 为权威 ——
        /// 必须在写回载荷前置为终态，否则 <c>UpdatePayloadAsync</c> 会用载荷内旧状态覆盖刚写入的 Status 列
        /// （表现为终态被回滚成 NotStarted，Completed/Faulted 查询恒 0）。</para></summary>
        private async Task<TaskExecutionStatus> TerminalizeAsync(
            string taskKey, TaskExecutionStatus from, TaskExecutionStatus to, CancellationToken ct)
        {
            // 终态提交不得被 worker 取消令牌截断：停机/取消路径也必须把终态写入持久化，避免 Running 孤儿。
            _ = ct;
            var finalizeToken = CancellationToken.None;
            var moved = await _persistence.UpdateStatusAsync(taskKey, from, to, finalizeToken).ConfigureAwait(false);
            var persisted = to;
            if (!moved)
            {
                // CAS 未命中：以持久化为准，绝不谎报目标终态（典型：完成与外部取消竞争）。
                var observed = await _persistence.GetAsync(taskKey, finalizeToken).ConfigureAwait(false);
                persisted = observed is IStatusAwareTaskPoolItem observedStatus ? observedStatus.Status : from;
                if (persisted != to)
                {
                    _states.Get(taskKey)?.TryTransitionTo(persisted, _ => true);
                    if (!TaskStatusSemantics.IsTerminal(persisted)) return persisted;
                }
            }

            // 以持久化最新快照为准（不拿消费期旧对象覆盖并发写入的 Failure/结果字段）。
            var latest = await _persistence.GetAsync(taskKey, finalizeToken).ConfigureAwait(false);
            if (latest is null)
            {
                _activeFlags[taskKey] = false;
                return persisted;
            }

            var dirty = false;
            if (latest is IStatusAwareTaskPoolItem statusAware && statusAware.Status != persisted)
            {
                statusAware.Status = persisted;
                dirty = true;
            }

            // 终态不得带 Active=true（重启回填/毒化对齐会把已终结任务重新当成可消费候选）。
            if (TaskStatusSemantics.IsTerminal(persisted)
                && latest is IActivatableTaskPoolItem activatable && activatable.Active)
            {
                activatable.Active = false;
                dirty = true;
            }

            if (dirty) await _persistence.UpdatePayloadAsync(taskKey, latest, finalizeToken).ConfigureAwait(false);

            if (TaskStatusSemantics.IsTerminal(persisted)) _activeFlags[taskKey] = false;
            return persisted;
        }

        /// <summary>激活判定：实现 <see cref="IActivatableTaskPoolItem"/> 的条目以 Active 标志为准；未实现（无激活语义）恒真（向后兼容）。</summary>
        private static bool IsActive(TItem item)
            => item is not IActivatableTaskPoolItem activatable || activatable.Active;

        /// <summary>在途任务心跳循环：周期以 Running→Running 条件更新刷新持久化 UpdatedAt（WHERE Status=Running，暂停/完成时自然失效），
        /// 使长期执行（长 LLM 调用）的 stuck Running 可经更新时间陈旧度被外部区分「工作中 vs 挂起/锁死」。心跳失败不阻断执行（仅观测性）。</summary>
        private async Task HeartbeatLoopAsync(string taskKey, CancellationToken ct)
        {
            if (_heartbeatIntervalMs <= 0) return;
            var interval = TimeSpan.FromMilliseconds(_heartbeatIntervalMs);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(interval, ct).ConfigureAwait(false);
                    try
                    {
                        await _persistence.UpdateStatusAsync(
                            taskKey, TaskExecutionStatus.Running, TaskExecutionStatus.Running, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 心跳写失败（如瞬时锁竞争）不阻断处理体，下一周期自然重试。
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        public async Task<GroupSubmitReceipt> SubmitGroupAsync(
            TaskGroupDescriptor group, IReadOnlyList<TItem> items, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(group);
            ArgumentNullException.ThrowIfNull(items);

            if (string.IsNullOrWhiteSpace(group.GroupKey))
                return GroupSubmitReceipt.Rejected(group.GroupKey ?? string.Empty, "GROUP_KEY_EMPTY");
            if (group.MemberKeys is null || group.MemberKeys.Count == 0)
                return GroupSubmitReceipt.Rejected(group.GroupKey, "GROUP_EMPTY");
            if (group.MemberKeys.Count > _groupMaxMembers)
                return GroupSubmitReceipt.Rejected(group.GroupKey, $"GROUP_TOO_MANY_MEMBERS({group.MemberKeys.Count}>{_groupMaxMembers})");
            if (items.Count != group.MemberKeys.Count)
                return GroupSubmitReceipt.Rejected(group.GroupKey, $"GROUP_MEMBER_COUNT_MISMATCH({items.Count}!={group.MemberKeys.Count})");
            if (group.MemberKeys.Distinct(StringComparer.Ordinal).Count() != group.MemberKeys.Count)
                return GroupSubmitReceipt.Rejected(group.GroupKey, "GROUP_DUPLICATE_MEMBER");
            if (TaskGroupScope.CurrentGroupKey is not null)
                return GroupSubmitReceipt.Rejected(group.GroupKey, "GROUP_NESTED");

            if (_groups.TryGetValue(group.GroupKey, out var existing))
            {
                // ERR-05：已存在组不冒充「新工作已受理」——显式 Accepted=false + 受控码（调用方可据此复用原组结果）。
                var code = Volatile.Read(ref existing.Settled) != 0 ? GroupErrorCode.AlreadySettled : GroupErrorCode.AlreadyExists;
                return new GroupSubmitReceipt(false, group.GroupKey, existing.MemberKeys.Count, code);
            }

            // ERR-10：组员唯一归属——同一任务不得同时属于两个组（组结算/取消会互相干扰）。
            foreach (var key in group.MemberKeys)
            {
                if (_taskGroup.TryGetValue(key, out var ownerGroup)
                    && !string.Equals(ownerGroup, group.GroupKey, StringComparison.Ordinal))
                    return GroupSubmitReceipt.Rejected(group.GroupKey,
                        $"{GroupErrorCode.MemberAlreadyEnrolled}:{key}@{ownerGroup}");
            }

            if (_dependencyProbe is not null)
            {
                bool hasDependency;
                try
                {
                    hasDependency = await _dependencyProbe.HasIntraGroupDependencyAsync(group.MemberKeys, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // ERR-11：读失败 ≠ 有依赖——显式受控码，不把存储故障伪装成依赖判定。
                    return GroupSubmitReceipt.Rejected(group.GroupKey, GroupErrorCode.ProbeReadFailed);
                }

                if (hasDependency)
                    return GroupSubmitReceipt.Rejected(group.GroupKey, GroupErrorCode.HasDependency);
            }
            else if (!_allowUnverifiedGroups)
            {
                // 探针缺失 ⇒ 默认拒收（C3 无法验证即不得成组；显式 AllowUnverifiedGroups 才放行）。
                return GroupSubmitReceipt.Rejected(group.GroupKey, GroupErrorCode.ProbeMissing);
            }

            var byKey = items.GroupBy(static i => i.TaskKey, StringComparer.Ordinal)
                             .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.Ordinal);
            foreach (var key in group.MemberKeys)
                if (!byKey.ContainsKey(key))
                    return GroupSubmitReceipt.Rejected(group.GroupKey, $"GROUP_MEMBER_NOT_FOUND:{key}");

            var state = new GroupState
            {
                Descriptor = group,
                MemberKeys = group.MemberKeys.ToArray(),
                StartedAt = DateTimeOffset.UtcNow,
            };
            if (!_groups.TryAdd(group.GroupKey, state))
                return GroupSubmitReceipt.Rejected(group.GroupKey, "GROUP_RACE_DUPLICATE");

            foreach (var key in state.MemberKeys) _taskGroup[key] = group.GroupKey;

            // P0-3：组级看门狗（声明 GroupTimeoutMs>0 才启用；0 = 不做）。
            ArmGroupWatchdog(state);

            var enqueued = new List<string>(state.MemberKeys.Count);
            try
            {
                foreach (var key in state.MemberKeys)
                {
                    ct.ThrowIfCancellationRequested();
                    await EnqueueAsync(byKey[key], ct).ConfigureAwait(false);
                    enqueued.Add(key);
                }
            }
            catch (Exception ex)
            {
                foreach (var key in enqueued)
                    await CancelAsync(key, CancellationToken.None).ConfigureAwait(false);
                foreach (var key in state.MemberKeys) _taskGroup.TryRemove(key, out _);
                _groups.TryRemove(group.GroupKey, out _);
                return GroupSubmitReceipt.Rejected(group.GroupKey, $"GROUP_ENQUEUE_FAILED:{ex.GetType().Name}");
            }

            return new GroupSubmitReceipt(true, group.GroupKey, state.MemberKeys.Count, null);
        }

        public async Task<TaskGroupResult> WaitGroupAsync(string groupKey, CancellationToken ct = default)
        {
            if (!_groups.TryGetValue(groupKey, out var group))
            {
                // P0-3：内存无组（重启/别实例）⇒ 读组生命周期存储；两者皆无才判不存在。
                if (_groupStore is not null
                    && await _groupStore.TryGetAsync(groupKey, ct).ConfigureAwait(false) is { } restored)
                    return restored;
                throw new KeyNotFoundException($"{GroupErrorCode.NotFound}: {groupKey}");
            }
            return await group.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
        }

        public async Task<int> CancelGroupAsync(string groupKey, CancellationToken ct = default)
        {
            if (!_groups.TryGetValue(groupKey, out var group)) return 0;
            var count = 0;
            foreach (var key in group.MemberKeys)
            {
                // ERR-40：只统计真实状态迁移（终态成员不重复计数，避免返还虚高取消数）。
                var state = _states.Get(key)?.CurrentState ?? TaskExecutionStatus.NotStarted;
                if (TaskStatusSemantics.IsTerminal(state))
                    continue;
                await CancelAsync(key, ct).ConfigureAwait(false);
                count++;
            }
            return count;
        }

        /// <summary>组结算单点（ERR-29）：无论由成员终态、看门狗超时还是外部取消触发，结果只写一次。</summary>
        private void SettleGroup(GroupState group, bool forceTimeout = false)
        {
            if (Interlocked.Exchange(ref group.Settled, 1) != 0) return;

            var timedOut = forceTimeout || Volatile.Read(ref group.TimedOut) != 0;
            var members = new List<TaskGroupMember>(group.MemberKeys.Count);
            foreach (var key in group.MemberKeys)
            {
                var memberStatus = MapStatus(_states.Get(key)?.CurrentState ?? TaskExecutionStatus.NotStarted);
                members.Add(new TaskGroupMember(
                    key,
                    timedOut && memberStatus is not (TaskGroupMemberStatus.Completed
                        or TaskGroupMemberStatus.Faulted or TaskGroupMemberStatus.Cancelled)
                        ? TaskGroupMemberStatus.Faulted
                        : memberStatus,
                    Diagnostic: timedOut ? GroupErrorCode.Timeout : null));
            }

            var status = timedOut ? TaskGroupMemberStatus.Faulted : ResolveGroupStatus(group, members);
            var result = new TaskGroupResult(
                group.Descriptor.GroupKey,
                EffectiveCompletion(group),
                status,
                members,
                _groupAudit?.Snapshot(group.Descriptor.GroupKey) ?? new NodeReuseStat(0, 0, 0),
                group.StartedAt,
                DateTimeOffset.UtcNow);

            foreach (var key in group.MemberKeys) _taskGroup.TryRemove(key, out _);
            group.Completion.TrySetResult(result);
            if (_groupStore is not null) _ = PersistGroupAsync(result);
        }

        /// <summary>组终态落库（后台）：失败必须可见（DrainFault），不阻断结算与等待者。</summary>
        private async Task PersistGroupAsync(TaskGroupResult result)
        {
            try
            {
                await _groupStore!.SaveAsync(result, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DrainFault?.Invoke(this, new InvalidOperationException(
                    $"GROUP_PERSIST_FAILED: {result.GroupKey}", ex));
            }
        }

        /// <summary>组级预算看门狗：超时显式结算 GROUP_TIMEOUT 并取消仍存活成员（不无限等待）。</summary>
        private void ArmGroupWatchdog(GroupState group)
        {
            if (_groupTimeoutMs <= 0) return;
            _ = WatchGroupTimeoutAsync(group);
        }

        private async Task WatchGroupTimeoutAsync(GroupState group)
        {
            try
            {
                await Task.Delay(_groupTimeoutMs).ConfigureAwait(false);
                if (Volatile.Read(ref group.Settled) != 0) return;
                if (Interlocked.Exchange(ref group.TimedOut, 1) != 0) return;

                foreach (var key in group.MemberKeys)
                    await CancelAsync(key, CancellationToken.None).ConfigureAwait(false);

                // 有界等待成员收敛：预算内未收敛即按当前状态强制结算（成员仍可被外部取消）。
                var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
                while (Volatile.Read(ref group.Settled) == 0 && DateTimeOffset.UtcNow < deadline)
                    await Task.Delay(50).ConfigureAwait(false);
                if (Volatile.Read(ref group.Settled) == 0) SettleGroup(group, forceTimeout: true);
            }
            catch (Exception ex)
            {
                // 看门狗自身故障可见化（不静默吞掉）。
                DrainFault?.Invoke(this, new InvalidOperationException(
                    $"{GroupErrorCode.Timeout}_WATCHDOG_FAULT: {group.Descriptor.GroupKey}", ex));
            }
        }

        private void UpdateGroupMembership(string taskKey)
        {
            if (!_taskGroup.TryGetValue(taskKey, out var groupKey)) return;
            if (!_groups.TryGetValue(groupKey, out var group)) return;
            if (Volatile.Read(ref group.Settled) != 0) return;

            var members = new List<TaskGroupMember>(group.MemberKeys.Count);
            foreach (var key in group.MemberKeys)
            {
                var memberStatus = MapStatus(_states.Get(key)?.CurrentState ?? TaskExecutionStatus.NotStarted);
                members.Add(new TaskGroupMember(key, memberStatus));
            }

            var allTerminal = members.All(static m => m.Status is TaskGroupMemberStatus.Completed
                or TaskGroupMemberStatus.Faulted or TaskGroupMemberStatus.Cancelled);
            if (!allTerminal)
            {
                if (group.Descriptor.Completion is TaskGroupCompletion.FailFast
                    && members.Any(static m => m.Status == TaskGroupMemberStatus.Faulted)
                    && Interlocked.Exchange(ref group.FailFastRequested, 1) == 0)
                {
                    var pending = members.Where(static m => m.Status is TaskGroupMemberStatus.NotStarted
                            or TaskGroupMemberStatus.Running or TaskGroupMemberStatus.Paused)
                        .Select(static m => m.TaskKey).ToArray();
                    _ = Task.WhenAll(pending.Select(k => CancelAsync(k)));
                }
                return;
            }

            SettleGroup(group);
        }

        private TaskGroupCompletion EffectiveCompletion(GroupState group)
            // ERR-06：null = 未声明才用缺省；显式声明（含 AllOf）不被缺省覆盖。
            => group.Descriptor.Completion ?? _groupDefaultCompletion;

        private TaskGroupMemberStatus ResolveGroupStatus(GroupState group, IReadOnlyList<TaskGroupMember> members)
        {
            var completed = members.Count(static m => m.Status == TaskGroupMemberStatus.Completed);
            var faulted = members.Any(static m => m.Status == TaskGroupMemberStatus.Faulted);
            var cancelled = members.Any(static m => m.Status == TaskGroupMemberStatus.Cancelled);

            var completion = EffectiveCompletion(group);

            switch (completion)
            {
                case TaskGroupCompletion.Quorum:
                    var quorum = group.Descriptor.Quorum > 0 ? group.Descriptor.Quorum
                        : _groupDefaultQuorum > 0 ? _groupDefaultQuorum
                        : (members.Count / 2) + 1;
                    return completed >= quorum ? TaskGroupMemberStatus.Completed : TaskGroupMemberStatus.Faulted;
                case TaskGroupCompletion.FailFast:
                case TaskGroupCompletion.AllOf:
                default:
                    if (faulted) return TaskGroupMemberStatus.Faulted;
                    if (cancelled) return TaskGroupMemberStatus.Cancelled;
                    return completed == members.Count ? TaskGroupMemberStatus.Completed : TaskGroupMemberStatus.Faulted;
            }
        }

        private static TaskGroupMemberStatus MapStatus(TaskExecutionStatus status) => status switch
        {
            TaskExecutionStatus.NotStarted => TaskGroupMemberStatus.NotStarted,
            TaskExecutionStatus.Running => TaskGroupMemberStatus.Running,
            TaskExecutionStatus.Paused => TaskGroupMemberStatus.Paused,
            TaskExecutionStatus.Completed => TaskGroupMemberStatus.Completed,
            TaskExecutionStatus.Faulted => TaskGroupMemberStatus.Faulted,
            TaskExecutionStatus.Cancelled => TaskGroupMemberStatus.Cancelled,
            _ => TaskGroupMemberStatus.NotStarted,
        };

        private sealed class GroupState
        {
            public required TaskGroupDescriptor Descriptor { get; init; }
            public required IReadOnlyList<string> MemberKeys { get; init; }
            public required DateTimeOffset StartedAt { get; init; }
            public TaskCompletionSource<TaskGroupResult> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int Settled;
            public int FailFastRequested;
            /// <summary>看门狗已判超时（结算按 GROUP_TIMEOUT 收敛，成员状态不伪造 Completed）。</summary>
            public int TimedOut;
        }

        private void Emit(string taskKey, TaskExecutionStatus from, TaskExecutionStatus to, string? reason)
        {
            TaskStateChanged?.Invoke(this, new TaskPoolStateChangedEventArgs(
                taskKey, from, to, reason,
                kind: _kinds.TryGetValue(taskKey, out var kind) ? kind : TaskPoolItemKind.Executable,
                active: !_activeFlags.TryGetValue(taskKey, out var active) || active));
            UpdateGroupMembership(taskKey);
        }
    }
}

