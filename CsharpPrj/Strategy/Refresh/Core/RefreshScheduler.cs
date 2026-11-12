using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;

namespace Strategy.Refresh.Core
{
    /// <summary>
    /// 刷新调度引擎（L1，唯一实现）：Change / Heartbeat / Fallback 三车道 + 单拍互斥 +
    /// 无进展退避 + 停滞熔断 + **有界**失败置回（确定性/致命失败不重排）+ 空闲零推送。
    /// <para>Change 立即出；Heartbeat 只由可执行租约驱动并按 <see cref="SlotRefreshState.NextDelay"/> 退避；
    /// Fallback 仅在无 Change / Heartbeat 时出。零领域：推送 / 租约 / 停滞处置均由端口注入。</para>
    /// </summary>
    public sealed class RefreshScheduler : IDisposable
    {
        /// <summary>单次推送（scope 集合=本拍变更范围，null=全量；false = 未送达 → 按失败身份裁决是否置回）。</summary>
        public delegate Task<bool> PushOnce(IReadOnlyCollection<string>? scopes, CancellationToken ct);

        private readonly RefreshSchedulerOptions _options;
        private readonly PushOnce _pushOnce;
        private readonly IInFlightSource? _inFlightSource;
        private readonly IRefreshStore? _store;
        private readonly IStallPolicy _stallPolicy;
        private readonly Action<RefreshSlotDiagnostics>? _onDiagnostics;
        private readonly Func<TimeSpan, TimerCallback, IDisposable> _timerFactory;
        private readonly object _gate = new();
        private readonly HashSet<string> _dirtyKeys = new(StringComparer.Ordinal);
        private readonly HashSet<string> _lowKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<IRefreshSource, Action<string?>> _handlers = new();
        private readonly Dictionary<string, DateTimeOffset> _nextDue = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> _progressTokens = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _heartbeatNoChange = new(StringComparer.Ordinal);
        private readonly HashSet<string> _stalled = new(StringComparer.Ordinal);
        private IDisposable? _timer;
        private IDisposable? _pollTimer;
        private int _ticking;
        private bool _dirtyAll;
        private bool _lowAll;
        private bool? _lastResult;
        private long _pushes;
        private long _suppressedHeartbeats;
        private int _consecutivePushFailures;
        private bool _retrySuspended;

        public RefreshScheduler(
            RefreshSchedulerOptions options,
            PushOnce pushOnce,
            IInFlightSource? inFlightSource = null,
            IRefreshStore? store = null,
            IStallPolicy? stallPolicy = null,
            Action<RefreshSlotDiagnostics>? onDiagnostics = null,
            Func<TimeSpan, TimerCallback, IDisposable>? timerFactory = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (_options.TickMs <= 0) throw new ArgumentOutOfRangeException(nameof(options));
            _pushOnce = pushOnce ?? throw new ArgumentNullException(nameof(pushOnce));
            _inFlightSource = inFlightSource;
            _store = store;
            _stallPolicy = stallPolicy ?? new LoggingStallPolicy();
            _onDiagnostics = onDiagnostics;
            _timerFactory = timerFactory
                ?? new Func<TimeSpan, TimerCallback, IDisposable>(
                    (interval, callback) => new Timer(callback, null, interval, interval));
        }

        public bool IsRunning { get { lock (_gate) return _timer is not null; } }

        public long PushCount => Interlocked.Read(ref _pushes);

        public long SuppressedHeartbeats => Interlocked.Read(ref _suppressedHeartbeats);

        /// <summary>起表（幂等）。</summary>
        public void Start()
        {
            lock (_gate)
                _timer ??= _timerFactory(TimeSpan.FromMilliseconds(_options.TickMs), OnTick);
        }

        /// <summary>停表（幂等；dirty / 租约状态保留，重启后可补推）。</summary>
        public void Stop()
        {
            lock (_gate) { _timer?.Dispose(); _timer = null; }
        }

        /// <summary>启用兜底轮询（Fallback 车道；低优先级，不抢占 Change / Heartbeat）。幂等。</summary>
        public void EnableIdlePolling(int intervalMs = RefreshContract.FallbackPollMs, string? scopeKey = null)
        {
            if (intervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(intervalMs));
            lock (_gate)
            {
                if (_pollTimer is not null) return;
                var key = string.IsNullOrWhiteSpace(scopeKey) ? null : scopeKey;
                _pollTimer = _timerFactory(TimeSpan.FromMilliseconds(intervalMs), _ => MarkDirty(key, RefreshPriority.Low));
            }
        }

        /// <summary>停兜底轮询（幂等）。</summary>
        public void DisableIdlePolling()
        {
            lock (_gate) { _pollTimer?.Dispose(); _pollTimer = null; }
        }

        /// <summary>
        /// 直连事件接线（按实例幂等）：把源的变化转发为 <see cref="MarkDirty(string?, RefreshPriority)"/>。
        /// <para><b>不是登记真源</b>：生产入口统一走 <see cref="RefreshRegistry"/>（登记 / 换实例替换 / 停旧源 / 退订全在那里）；
        /// 本方法仅保留给直连调度器与测试，不再参与登记语义。</para>
        /// </summary>
        public bool RegisterSource(IRefreshSource source)
        {
            ArgumentNullException.ThrowIfNull(source);
            Action<string?> handler = scope => MarkDirty(scope, source.Priority);
            lock (_gate)
            {
                if (_handlers.ContainsKey(source)) return false;
                _handlers[source] = handler;
            }
            source.Changed += handler;
            source.Start();
            return true;
        }

        /// <summary>解除直连事件接线（按实例；幂等）。返回 true = 实际移除。</summary>
        public bool UnregisterSource(IRefreshSource source)
        {
            if (source is null) return false;
            Action<string?>? handler;
            lock (_gate)
            {
                if (!_handlers.TryGetValue(source, out handler)) return false;
                _handlers.Remove(source);
            }
            source.Changed -= handler;
            source.Stop();
            return true;
        }

        /// <summary>标记「全量有变化待刷新」（Change 车道）。</summary>
        public void MarkDirty()
        {
            lock (_gate)
            {
                _dirtyAll = true;
                ResetHeartbeatSlotsLocked(_options.UtcNow());
            }
        }

        /// <summary>标记「某范围有变化待刷新」（空/空白键等价于全量）。</summary>
        public void MarkDirty(string? scopeKey)
            => MarkDirty(scopeKey, RefreshPriority.High);

        /// <summary>按优先级标记变化（Low 不抢占 Change / Heartbeat）。</summary>
        public void MarkDirty(string? scopeKey, RefreshPriority priority)
        {
            if (string.IsNullOrWhiteSpace(scopeKey))
            {
                lock (_gate)
                {
                    if (priority == RefreshPriority.Low) _lowAll = true;
                    else
                    {
                        _dirtyAll = true;
                        ResetHeartbeatSlotsLocked(_options.UtcNow());
                    }
                }
                return;
            }

            var key = scopeKey!;
            lock (_gate)
            {
                if (priority == RefreshPriority.Low)
                {
                    _lowKeys.Add(key);
                    return;
                }
                _dirtyKeys.Add(key);
                _nextDue[key] = _options.UtcNow();
                _stalled.Remove(key);
                _heartbeatNoChange[key] = 0;
                ResetHeartbeatSlotsLocked(_options.UtcNow());
            }
        }

        private void ResetHeartbeatSlotsLocked(DateTimeOffset now)
        {
            foreach (var slot in _nextDue.Keys.ToArray())
            {
                _nextDue[slot] = now;
                _stalled.Remove(slot);
                _heartbeatNoChange[slot] = 0;
            }
            if (_store is null) return;
            foreach (var slot in _nextDue.Keys.ToArray())
                _store.ResetProgress(slot, now);
        }

        /// <summary>
        /// 驱动一拍：Change → Heartbeat → Fallback 依次裁决；全空 ⇒ 零推送。
        /// <para>返回值 = 本拍是否**真的执行**：<c>false</c> 表示被在飞一拍的重入闸挡回（脏集未消费）。
        /// 调用方据此区分「已服务」与「被挡回」，不得把被挡回记成已服务（E-05）。</para>
        /// </summary>
        public async Task<bool> TickAsync()
        {
            // 重入闸下沉到**唯一入口**：定时器 OnTick 与宿主 Kick 都经过这里，同一时刻只允许一拍。
            // 跳过语义：直接返回且**不产生任何副作用**——脏标记/心跳到期表一概不动，留给在飞那一拍或下一拍。
            if (Interlocked.Exchange(ref _ticking, 1) == 1)
            {
                // 「被闸挡住」与「跑了但炸了」必须可区分：各自计数，互不掩盖。
                Interlocked.Increment(ref _tickSkips);
                return false;
            }

            try
            {
                var now = _options.UtcNow();
                RefreshTrigger trigger;
                IReadOnlyCollection<string>? scopes;
                lock (_gate)
                {
                    if (_dirtyAll || _dirtyKeys.Count > 0)
                    {
                        trigger = RefreshTrigger.Change;
                        scopes = _dirtyAll ? null : new List<string>(_dirtyKeys);
                        _dirtyAll = false;
                        _dirtyKeys.Clear();
                    }
                    else if (_lowAll || _lowKeys.Count > 0)
                    {
                        trigger = RefreshTrigger.Fallback;
                        scopes = _lowAll ? null : new List<string>(_lowKeys);
                        _lowAll = false;
                        _lowKeys.Clear();
                    }
                    else
                    {
                        trigger = RefreshTrigger.Heartbeat;
                        scopes = null;
                    }
                }

                if (trigger == RefreshTrigger.Heartbeat)
                {
                    var due = await PickDueHeartbeatsAsync(now).ConfigureAwait(false);
                    if (due.Count == 0) return true;
                    scopes = due;
                }

                Interlocked.Increment(ref _pushes);
                bool ok;
                RefreshFailure? failure;
                // 把本拍车道显式带进推送链路（AsyncLocal）：下游渲染/诊断可回答「谁触发的标脏」。
                using (RefreshCycleContext.Enter(trigger))
                {
                    ok = await _pushOnce(scopes, CancellationToken.None).ConfigureAwait(false);
                    // 必须在上下文存活期内取失败身份（Dispose 后上下文即清空）。
                    failure = RefreshCycleContext.Failure;
                }
                ReportIfChanged(ok);

                if (!ok)
                {
                    // 失败身份来自本拍上下文（渲染/落地侧写入）：调度层据此区分「可重试」与「不可重试」。
                    int attempts;
                    bool terminal;
                    lock (_gate)
                    {
                        _consecutivePushFailures += 1;
                        attempts = _consecutivePushFailures;
                        terminal = IsTerminalFailure(failure, attempts);
                        if (terminal) _retrySuspended = true;
                    }

                    if (!terminal)
                    {
                        // 有界置回（at-least-once）：Change / Fallback 按本拍范围重标脏；
                        // Heartbeat 因 _nextDue 未推进而下一拍自然重试。
                        RequeueOnFailure(trigger, scopes);
                    }
                    else if (trigger == RefreshTrigger.Heartbeat && scopes is not null)
                    {
                        // 终止必须同时推进到期时间：否则之后每一拍都会命中同一次失败。
                        ScheduleNext(now, scopes);
                    }

                    ReportDiagnostics(trigger, scopes, terminal);
                    return true;
                }

                lock (_gate)
                {
                    _consecutivePushFailures = 0;
                    _retrySuspended = false;
                }

                if (trigger == RefreshTrigger.Heartbeat && scopes is not null)
                    ScheduleNext(now, scopes);

                ReportDiagnostics(trigger, scopes);
                return true;
            }
            finally
            {
                Interlocked.Exchange(ref _ticking, 0);
                SignalTickIdle();
            }
        }

        /// <summary>
        /// 等在飞一拍结束（帧边界）：被 <c>_ticking</c> 挡回的调用方据此在原拍结束后立即重试，
        /// 而不是等下一次表拍（1000ms）。无在飞拍 ⇒ 立即完成。
        /// </summary>
        public Task WaitForTickIdleAsync()
        {
            lock (_tickIdleGate)
            {
                if (Volatile.Read(ref _ticking) == 0) return Task.CompletedTask;
                return (_tickIdle ??= new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
        }

        private void SignalTickIdle()
        {
            TaskCompletionSource<bool>? waiters;
            lock (_tickIdleGate)
            {
                waiters = _tickIdle;
                _tickIdle = null;
            }
            waiters?.TrySetResult(true);
        }

        private readonly object _tickIdleGate = new();
        private TaskCompletionSource<bool>? _tickIdle;

        /// <summary>
        /// 未送达置回：只恢复本拍被清空的 dirty 标记，不重置退避 / 熔断历史（那是 MarkDirty 的语义，不是失败的语义）。
        /// <para>Heartbeat 车道无需恢复：<see cref="ScheduleNext"/> 只在成功时推进 <c>_nextDue</c>，失败后下一拍仍到期。</para>
        /// </summary>
        private void RequeueOnFailure(RefreshTrigger trigger, IReadOnlyCollection<string>? scopes)
        {
            lock (_gate)
            {
                switch (trigger)
                {
                    case RefreshTrigger.Change:
                        if (scopes is null) _dirtyAll = true;
                        else foreach (var key in scopes) _dirtyKeys.Add(key);
                        break;
                    case RefreshTrigger.Fallback:
                        if (scopes is null) _lowAll = true;
                        else foreach (var key in scopes) _lowKeys.Add(key);
                        break;
                    default:
                        break;
                }
            }
        }

        /// <summary>
        /// 失败是否终止重排：确定性失败 / 设备级致命直接终止；其余按「连续未送达上限」收敛。
        /// <para>失败身份缺失（旧 renderer 只返回 bool）⇒ 沿用旧语义，仅受上限约束。</para>
        /// </summary>
        private bool IsTerminalFailure(RefreshFailure? failure, int attempts)
        {
            if (failure is { Retryable: false }) return true;
            var limit = Math.Max(1, _options.MaxConsecutivePushFailures);
            return attempts >= limit;
        }

        private async Task<IReadOnlyCollection<string>> PickDueHeartbeatsAsync(DateTimeOffset now)
        {
            var leases = await SnapshotAsync().ConfigureAwait(false);
            var present = new HashSet<string>(StringComparer.Ordinal);
            var due = new List<string>();
            foreach (var lease in leases)
            {
                if (!IsExecutable(lease, now)) continue;
                present.Add(lease.Key);

                bool hasToken;
                string? lastToken;
                lock (_gate) hasToken = _progressTokens.TryGetValue(lease.Key, out lastToken);
                if (!hasToken)
                {
                    lock (_gate)
                    {
                        _progressTokens[lease.Key] = lease.ProgressToken;
                        _nextDue[lease.Key] = now;
                        _heartbeatNoChange[lease.Key] = 0;
                    }
                }
                else if (!string.Equals(lastToken, lease.ProgressToken, StringComparison.Ordinal))
                {
                    lock (_gate)
                    {
                        _progressTokens[lease.Key] = lease.ProgressToken;
                        _nextDue[lease.Key] = now;
                        _stalled.Remove(lease.Key);
                        _heartbeatNoChange[lease.Key] = 0;
                    }
                    _store?.ResetProgress(lease.Key, now);
                }

                DateTimeOffset next;
                bool stalled;
                lock (_gate)
                {
                    if (!_nextDue.TryGetValue(lease.Key, out next))
                    {
                        next = now;
                        _nextDue[lease.Key] = next;
                    }
                    stalled = _stalled.Contains(lease.Key);
                }
                if (now < next) continue;

                var state = _store?.GetState(lease.Key) ?? SlotRefreshState.Empty;
                if (state.LastOutcome == RefreshOutcome.Changed)
                {
                    lock (_gate)
                    {
                        _stalled.Remove(lease.Key);
                        _heartbeatNoChange[lease.Key] = 0;
                    }
                    stalled = false;
                }
                if (stalled) continue;

                int noChange;
                lock (_gate) _heartbeatNoChange.TryGetValue(lease.Key, out noChange);
                if (ShouldStall(lease, state, noChange, now))
                {
                    if (MarkStalled(lease.Key))
                    {
                        Interlocked.Increment(ref _suppressedHeartbeats);
                        _ = _stallPolicy.OnStalledAsync(lease.Key, leases, state, CancellationToken.None);
                    }
                    continue;
                }

                due.Add(lease.Key);
            }

            lock (_gate)
            {
                foreach (var key in _nextDue.Keys.Where(k => !present.Contains(k)).ToArray())
                {
                    _nextDue.Remove(key);
                    _progressTokens.Remove(key);
                    _heartbeatNoChange.Remove(key);
                    _stalled.Remove(key);
                }
            }
            return due;
        }

        private static bool IsExecutable(InFlightLease lease, DateTimeOffset now)
        {
            if (!lease.Active) return false;
            if (!string.Equals(lease.Kind, InFlightLease.ExecutableKind, StringComparison.OrdinalIgnoreCase)) return false;
            if (lease.Deadline is { } deadline && deadline <= now) return false;
            return true;
        }

        private bool ShouldStall(InFlightLease lease, SlotRefreshState state, int heartbeatNoChange, DateTimeOffset now)
        {
            if (lease.Deadline is { } deadline && deadline <= now) return true;
            if (now - lease.LastHeartbeatAt > TimeSpan.FromMilliseconds(_options.StallWindowMs)) return true;
            return Math.Max(state.ConsecutiveNoChange, heartbeatNoChange) >= _options.StallAfterNoChange;
        }

        private bool MarkStalled(string key)
        {
            lock (_gate) return _stalled.Add(key);
        }

        private void ScheduleNext(DateTimeOffset now, IReadOnlyCollection<string> keys)
        {
            lock (_gate)
            {
                foreach (var key in keys)
                {
                    _heartbeatNoChange.TryGetValue(key, out var pushed);
                    pushed += 1;
                    _heartbeatNoChange[key] = pushed;

                    var state = _store?.GetState(key) ?? SlotRefreshState.Empty;
                    var exponent = Math.Min(Math.Max(state.ConsecutiveNoChange, pushed),
                        RefreshContract.ProgressBackoffMaxExponent);
                    var delayMs = (long)_options.TickMs * (1L << exponent);
                    if (delayMs > _options.MaxHeartbeatMs) delayMs = _options.MaxHeartbeatMs;
                    _nextDue[key] = now + TimeSpan.FromMilliseconds(delayMs);
                }
            }
        }

        private async Task<IReadOnlyList<InFlightLease>> SnapshotAsync()
        {
            if (_inFlightSource is null) return Array.Empty<InFlightLease>();
            try
            {
                return await _inFlightSource.SnapshotAsync(CancellationToken.None).ConfigureAwait(false)
                       ?? Array.Empty<InFlightLease>();
            }
            catch
            {
                return Array.Empty<InFlightLease>();
            }
        }

        /// <summary>直接推送一次刷新请求（不经过车道裁决；返回 false = 未送达且已终止重排）。</summary>
        public async Task<bool> PushOnceAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _pushes);
            bool ok;
            RefreshFailure? failure;
            using (RefreshCycleContext.Enter(RefreshTrigger.Manual))
            {
                ok = await _pushOnce(null, ct).ConfigureAwait(false);
                failure = RefreshCycleContext.Failure;
            }
            ReportIfChanged(ok);

            bool retry;
            lock (_gate)
            {
                if (ok)
                {
                    _consecutivePushFailures = 0;
                    _retrySuspended = false;
                    retry = false;
                }
                else
                {
                    _consecutivePushFailures += 1;
                    retry = !IsTerminalFailure(failure, _consecutivePushFailures);
                    _retrySuspended = !retry;
                }
            }

            if (retry) MarkDirty();
            return ok;
        }

        private void ReportDiagnostics(
            RefreshTrigger trigger, IReadOnlyCollection<string>? scopes, bool retrySuspended = false)
        {
            if (_onDiagnostics is null || scopes is null) return;
            foreach (var slot in scopes)
            {
                var state = _store?.GetState(slot) ?? SlotRefreshState.Empty;
                _onDiagnostics(new RefreshSlotDiagnostics(
                    slot, trigger, state.LastOutcome, state.LastDeliveredVersion, state.LastProgressToken,
                    state.ConsecutiveNoChange, state.ConsecutiveDeliveryFailures, state.NextDelay,
                    0, state.LastChangedAt, state.NoProgressSince,
                    PushCount, 0, SuppressedHeartbeats,
                    state.LastFailure, retrySuspended));
            }
        }

        private void OnTick(object? state)
        {
            // 显式观察异常：TickAsync 只有 try/finally（无 catch），异常会留在 Task 里；
            // fire-and-forget 的未观察异常只在 GC 时进 UnobservedTaskException（默认静默、不终止进程），
            // 结果是「跑了但炸了」看起来和「被闸挡住没跑」一样。必须在这里落地观察。
            var tick = TickAsync();
            if (tick.IsCompleted)
            {
                if (tick.IsFaulted) ReportTickFault(tick.Exception!);
                return;
            }

            _ = tick.ContinueWith(
                static (t, self) => ((RefreshScheduler)self!).ReportTickFault(t.Exception!),
                this,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>被重入闸挡掉的进入次数（所有入口合计：定时器 + 宿主 Kick）。与 <see cref="TickFaults"/> 分开计数。</summary>
        public long SkippedTicks => Interlocked.Read(ref _tickSkips);

        /// <summary>拍异常次数（已在 <see cref="OnTick"/> 显式观察，不依赖 UnobservedTaskException）。</summary>
        public long TickFaults => Interlocked.Read(ref _tickFaults);

        /// <summary>拍异常通知（观察点）：订阅方负责记录到日志；未订阅时至少保留 <see cref="TickFaults"/> 计数。</summary>
        public event Action<Exception>? TickFaulted;

        private void ReportTickFault(Exception error)
        {
            Interlocked.Increment(ref _tickFaults);
            TickFaulted?.Invoke(error);
        }

        private long _tickSkips;
        private long _tickFaults;

        private void ReportIfChanged(bool ok)
        {
            lock (_gate)
            {
                if (_lastResult == ok) return;
                _lastResult = ok;
            }
        }

        /// <summary>停表 + 停兜底轮询 + 注销全部刷新源。</summary>
        public void Dispose()
        {
            IRefreshSource[] sources;
            Action<string?>[] handlers;
            lock (_gate)
            {
                sources = new List<IRefreshSource>(_handlers.Keys).ToArray();
                handlers = new List<Action<string?>>(_handlers.Values).ToArray();
                _handlers.Clear();
            }
            for (var i = 0; i < sources.Length; i++)
            {
                sources[i].Changed -= handlers[i];
                sources[i].Stop();
            }
            DisableIdlePolling();
            Stop();
        }
    }

    /// <summary>
    /// 刷新周期上下文（AsyncLocal）：把本拍车道与失败身份带到下游，不修改 <see cref="RefreshRequest"/> 契约。
    /// <para><see cref="Trigger"/> 只回答「谁触发的这一拍」（Change / Heartbeat / Fallback / Manual）；
    /// 脏源（pointer/light/layout）仍由 <see cref="RefreshRequest.Scopes"/> 携带。</para>
    /// <para><see cref="Failure"/> 由渲染/落地面用 <see cref="ReportFailure"/> 写入，调度面在推送返回后读取，
    /// 因此失败穿越调度层时仍保留阶段 / 原因码 / 主体 / 重试分类。</para>
    /// </summary>
    public static class RefreshCycleContext
    {
        private sealed class CycleState
        {
            internal CycleState(RefreshTrigger trigger) => Trigger = trigger;

            internal RefreshTrigger Trigger { get; }

            internal RefreshFailure? Failure { get; set; }
        }

        private static readonly AsyncLocal<CycleState?> Current = new();

        /// <summary>本拍车道（无上下文 ⇒ null）。</summary>
        public static RefreshTrigger? Trigger => Current.Value?.Trigger;

        /// <summary>本拍失败身份（无失败 / 无上下文 ⇒ null）。</summary>
        public static RefreshFailure? Failure => Current.Value?.Failure;

        /// <summary>进入本拍上下文；已有上下文不覆盖（外层真实车道优先）。</summary>
        public static IDisposable Enter(RefreshTrigger trigger)
        {
            if (Current.Value is not null) return EmptyScope.Instance;
            Current.Value = new CycleState(trigger);
            return new Scope();
        }

        /// <summary>
        /// 记录本拍失败身份（null ⇒ 清除）。
        /// <para>只改共享状态对象的字段、不替换 AsyncLocal 值：async 方法内的赋值不会回流到调用方，
        /// 而字段变更对共享同一实例的调度器立即可见。</para>
        /// </summary>
        public static void ReportFailure(RefreshFailure? failure)
        {
            var state = Current.Value;
            if (state is not null) state.Failure = failure;
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() => Current.Value = null;
        }

        private sealed class EmptyScope : IDisposable
        {
            internal static readonly EmptyScope Instance = new();

            public void Dispose()
            {
            }
        }
    }
}


