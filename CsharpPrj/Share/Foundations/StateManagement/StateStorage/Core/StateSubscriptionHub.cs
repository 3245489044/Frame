using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Share.StateManagement
{
    /// <summary>
    /// 同一订阅 hub 上的“存储写入 → 版本分配 → 发布”顺序门。
    /// 以 hub 实例为弱键，StateCenter 与 StateTransaction 共用同一把锁；无需扩展 IStateSubscriptionHub。
    /// </summary>
    public static class StateWriteOrder
    {
        private sealed class Gate
        {
            public readonly object Sync = new();
            public int Depth;
        }

        private static readonly ConditionalWeakTable<object, Gate> HubGates = new();

        public static IDisposable Enter(object hub, StateKey key)
        {
            ArgumentNullException.ThrowIfNull(hub);
            var gate = HubGates.GetValue(hub, static _ => new Gate());
            // 每 hub 单门 + 事务逐 op 进出，避免交叉持键锁在外部回调重入时形成锁序反转。
            Monitor.Enter(gate.Sync);
            gate.Depth++;
            return new GateLease(hub, gate);
        }

        private sealed class GateLease : IDisposable
        {
            private object? _hub;
            private Gate? _gate;

            public GateLease(object hub, Gate gate)
            {
                _hub = hub;
                _gate = gate;
            }

            public void Dispose()
            {
                var hub = Interlocked.Exchange(ref _hub, null);
                var gate = Interlocked.Exchange(ref _gate, null);
                if (gate is null) return;

                gate.Depth--;
                var outermost = gate.Depth == 0;
                Monitor.Exit(gate.Sync);

                // 必须先释放写门再执行外部回调；最外层负责排空。内层/回调重入只入队，不抢投。
                if (outermost && hub is StateSubscriptionHub orderedHub)
                    orderedHub.DrainPending();
            }
        }
    }

    /// <summary>
    /// 订阅中枢：每 (namespace, scope) 维护版本表，Publish 陈旧版本提升为 last+1（不丢弃，防并发丢写）；
    /// handler 异常隔离（单 handler 失败不影响其余）。投影器唯一数据源。
    /// </summary>
    public sealed class StateSubscriptionHub : IStateSubscriptionHub
    {
        private readonly ConcurrentDictionary<string, List<SubscriptionEntry>> _subscriptions = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<(string Namespace, string Scope), long> _lastSeen = new();
        private readonly object _versionLock = new();
        private readonly Queue<PendingPublication> _pending = new();
        private readonly object _dispatchGate = new();
        private bool _draining;
        private bool _disposed;
        // 总线-1：发布派发器（可空）。null = 内联同步执行订阅 handler（现状零回归）；
        // 非 null = 交付订阅回调经派发器（后台串行/按订阅上下文回投），使写线程只提交发布、不被订阅回调阻塞/封送（D3 线程解耦）。
        private volatile IPublishDispatcher? _dispatcher;

        /// <summary>配置发布派发器（总线-1 解耦点）。默认不配置（内联，零回归）；幂等——重复配置以首次非 null 为准。
        /// 建议在首次 Publish（投影启动）前由组合根调用；异步派发需保证同一发布内 delivery 相对顺序并按订阅者线程模型回投。</summary>
        public StateSubscriptionHub ConfigureDispatch(IPublishDispatcher? dispatcher)
        {
            if (dispatcher is not null && _dispatcher is null)
                _dispatcher = dispatcher;
            return this;
        }


        private sealed record SubscriptionEntry(
            string StateNamespace,
            string? Scope,
            Action<StateKey, StateSnapshot<object?>> Handler);

        public IDisposable Subscribe(
            string stateNamespace,
            string? scope,
            Action<StateKey, StateSnapshot<object?>> handler)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stateNamespace);
            PortGuard.Required(handler, nameof(handler));
            ThrowIfDisposed();

            var entry = new SubscriptionEntry(stateNamespace, scope, handler);
            var list = _subscriptions.GetOrAdd(stateNamespace, _ => new List<SubscriptionEntry>());
            lock (list)
            {
                list.Add(entry);
            }

            return new Subscription(this, stateNamespace, entry);
        }

        /// <summary>
        /// 自动分配版本发布：版本在锁内原子分配并落表，保证同一 (namespace, scope) 下单调递增且不丢发布
        /// （修复并发事务各自读 lastSeen+1 导致的版本冲突被去重丢弃的竞态，E1）。
        /// </summary>
        public void Publish(StateKey key, object? value, string? source = null)
        {
            using (StateWriteOrder.Enter(this, key))
            {
                var nsScope = (key.Namespace, key.Scope);
                long version;
                lock (_versionLock)
                {
                    version = (_lastSeen.TryGetValue(nsScope, out var l) ? l : 0L) + 1;
                    _lastSeen[nsScope] = version;
                }

                Enqueue(new PendingPublication(key, value, version, source));
            }
        }

        public void Publish(StateKey key, object? value, long version, string? source = null)
        {
            using (StateWriteOrder.Enter(this, key))
            {
                var nsScope = (key.Namespace, key.Scope);

                // 显式版本：仍须在锁内保证单调。冲突（并发重排/重复）时提升为 last+1 而非丢弃，
                // 避免合法发布因版本号被误判为陈旧而静默丢失。
                lock (_versionLock)
                {
                    var last = _lastSeen.TryGetValue(nsScope, out var l) ? l : 0L;
                    if (version <= last)
                        version = last + 1;
                    _lastSeen[nsScope] = version;
                }

                Enqueue(new PendingPublication(key, value, version, source));
            }
        }

        private readonly record struct PendingPublication(
            StateKey Key, object? Value, long Version, string? Source);

        private void Enqueue(PendingPublication publication)
        {
            lock (_dispatchGate)
                _pending.Enqueue(publication);
        }

        /// <summary>
        /// 最外层写门释放后调用。同一时刻只有一个排空者；handler/dispatcher 重入写只入队，
        /// 由当前排空循环继续，因而 B 不会在 A 的后续订阅者之前投递。
        /// </summary>
        internal void DrainPending()
        {
            lock (_dispatchGate)
            {
                if (_draining) return;
                _draining = true;
            }

            try
            {
                while (true)
                {
                    PendingPublication publication;
                    lock (_dispatchGate)
                    {
                        if (_pending.Count == 0)
                        {
                            _draining = false;
                            return;
                        }
                        publication = _pending.Dequeue();
                    }

                    Deliver(publication);
                }
            }
            catch
            {
                lock (_dispatchGate)
                    _draining = false;
                throw;
            }
        }

        private void Deliver(PendingPublication publication)
        {
            var (key, value, version, source) = publication;
            if (!_subscriptions.TryGetValue(key.Namespace, out var list))
                return;

            List<SubscriptionEntry> snapshot;
            lock (list)
                snapshot = list.ToList();
            if (snapshot.Count == 0) return;

            var snapshotObj = new StateSnapshot<object?>(value, version, DateTime.UtcNow, source);
            var dispatcher = _dispatcher;
            foreach (var entry in snapshot)
            {
                if (entry.Scope != null &&
                    !string.Equals(entry.Scope, key.Scope, StringComparison.Ordinal))
                {
                    continue;
                }

                // 未配置派发器：在排空者线程内联执行；配置后：严格按版本/订阅顺序提交。
                // dispatcher 若内联执行，重入写会看到 _draining=true，同样不会抢投。
                if (dispatcher is null)
                    InvokeSafe(entry.Handler, key, snapshotObj);
                else
                    dispatcher.Dispatch(() => InvokeSafe(entry.Handler, key, snapshotObj));
            }
        }

        /// <summary>handler 调用包装：异常隔离（单 handler 失败不影响其余）——无论派发器内联还是异步，隔离都在此内联保证。</summary>
        private static void InvokeSafe(Action<StateKey, StateSnapshot<object?>> handler, StateKey key, StateSnapshot<object?> snapshot)
        {
            try
            {
                handler(key, snapshot);
            }
            catch
            {
                // handler 异常隔离：单 handler 失败不影响其余
            }
        }

        public long GetLastVersion(string stateNamespace, string scope)
            => _lastSeen.TryGetValue((stateNamespace, scope), out var v) ? v : 0L;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _subscriptions.Clear();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(StateSubscriptionHub));
        }

        private sealed class Subscription : IDisposable
        {
            private readonly StateSubscriptionHub _hub;
            private readonly string _namespace;
            private readonly SubscriptionEntry _entry;
            private bool _disposed;

            public Subscription(StateSubscriptionHub hub, string stateNamespace, SubscriptionEntry entry)
            {
                _hub = hub;
                _namespace = stateNamespace;
                _entry = entry;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;

                if (_hub._subscriptions.TryGetValue(_namespace, out var list))
                {
                    lock (list)
                    {
                        list.Remove(_entry);
                    }
                }
            }
        }
    }
}
