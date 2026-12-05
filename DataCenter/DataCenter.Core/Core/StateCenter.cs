using System.Collections.Concurrent;
using BasicMethod.Block;
using DataCenter.Abstractions.Cells;
using Operation.StateBlock.Core.Compat;
using Share.StateManagement;
using TConfig;
using TConfig.ContextFrame.Abstractions;
using ShareStateStore = Share.StateManagement.IStateStore;

namespace Operation.StateBlock.Core
{
    /// <summary>
    /// 数据单元宿主（端口侧接缝）—— 使分层键客户端在端口真源上工作，而不经引擎存储契约。
    /// </summary>
    public interface IDataCellProvider
    {
        /// <summary>根数据单元（端口真源）。</summary>
        IDataCell Root { get; }
    }

    /// <summary>
    /// 状态中心（StateCenter）——全量状态唯一权威。
    /// 存储后端经端口 <see cref="IDataCell"/> 接入（主路径）；引擎存储（IStorageCell）经 Compat 适配器接入（G2 迁移期兼容）。
    /// 聚合：StateManager 语义（scope 分区）、StateOrchestrator（Actor）、StateSubscriptionHub、
    /// 三个生命周期 Provider（未注册前调用抛异常，装配顺序可见）。
    /// </summary>
    public sealed class StateCenter : IStateCenter, IDataCellProvider
    {
        private readonly IDataCell _root;
        private readonly IDataCellFactory _factory;
        private readonly IStorageCell? _legacyCell;
        private DataCellStorageView? _rootView;
        private readonly StateSubscriptionHub _hub;
        private readonly StateStore _globalStore;
        private readonly StateOrchestrator _orchestrator;
        private readonly ConcurrentDictionary<string, ShareStateStore> _scopeStores = new(StringComparer.Ordinal);
        private readonly object _scopeGate = new();

        private IScopeLifecycle? _scopeLifecycle;
        private ICompositionLifecycle? _compositionLifecycle;
        private IContainerLifecycle? _containerLifecycle;
        private readonly IPublishDispatcher? _dispatcher;
        private bool _disposed;

        /// <summary>
        /// 端口后端构造（G2 主路径）—— 签名内不含任何引擎/宿主设施类型。
        /// </summary>
        /// <param name="root">根数据单元（端口实现，如 InMemoryDataCell）。</param>
        /// <param name="factory">scope 分区子单元工厂；null = 内存工厂。</param>
        /// <param name="publishDispatcher">可选派发器：null = 内联同步交付订阅回调；非 null = 出队解耦写线程。</param>
        public StateCenter(IDataCell root, IDataCellFactory? factory = null, IPublishDispatcher? publishDispatcher = null)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _factory = factory ?? new InMemoryDataCellFactory();
            _dispatcher = publishDispatcher;
            _hub = new StateSubscriptionHub().ConfigureDispatch(publishDispatcher);
            _globalStore = new StateStore(_root, publishDispatcher);
            _orchestrator = new StateOrchestrator(_globalStore);
        }

        /// <summary>
        /// 引擎后端构造（迁移期兼容：IStorageCell 经 <see cref="StorageCellAdapter"/> 接入端口，存量消费方零改动）。
        /// </summary>
        public StateCenter(IStorageCell cell, IPublishDispatcher? publishDispatcher = null)
            : this(cell, null, publishDispatcher)
        {
        }

        /// <summary>
        /// 引擎后端构造（指定 scope 分区载体工厂；F-35 方案 A）。
        /// <para>
        /// 分区载体<b>按后端选择</b>：legacy 后端须经引擎 <c>CreateChildCell</c> 派生会话子单元并把该子单元适配为
        /// <see cref="IDataCell"/>（否则 scope 状态落入与引擎无关的内存子单元：无引擎快照语义）。工厂由持有引擎实现的上层
        /// （<c>DataCenter.Adapters.StorageCellPartitionFactory</c>）提供；null = 端口内存工厂（迁移期默认，行为不变）。
        /// </para>
        /// </summary>
        public StateCenter(IStorageCell cell, IDataCellFactory? partitionCellFactory, IPublishDispatcher? publishDispatcher = null)
            : this(new StorageCellAdapter(cell ?? throw new ArgumentNullException(nameof(cell))), partitionCellFactory, publishDispatcher)
        {
            _legacyCell = cell;
        }

        /// <summary>根数据单元（分层键客户端经此访问端口真源）。</summary>
        public IDataCell Root => _root;

        // ── IStateCenter ──

        /// <summary>统一存储后端：兼容后端直返原实例（零语义漂移）；端口后端返回契约视图。</summary>
        public IStorageCell Cell => _legacyCell ?? (_rootView ??= new DataCellStorageView(_root));

        public ShareStateStore GlobalStore => _globalStore;

        public ShareStateStore GetOrCreateScope(string scope)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(scope);
            ThrowIfDisposed();

            // 创建与释放共用 scopeGate：避免 GetOrAdd 工厂并发执行时落选实例已订阅却无人 Dispose。
            lock (_scopeGate)
            {
                ThrowIfDisposed();
                if (_scopeStores.TryGetValue(scope, out var existing))
                    return existing;

                var scopeCell = _factory.CreateChild($"StateCenter.Scope.{scope}", _root);
                var created = new StateStore(scopeCell, _dispatcher);
                _scopeStores.TryAdd(scope, created);
                return created;
            }
        }

        /// <summary>
        /// 开启事务。载体纪律（F-50）：<paramref name="scope"/> 非空 → 事务落 <b>scope 分区子单元</b>
        /// （分区隔离：根单元与 scope 分区互不可见）；无 scope → 落根单元。
        /// 注意与非事务 <see cref="Write{TState}(StateKey, TState, StorageLayer, string?)"/> 的载体差异：
        /// 后者按「scope 是键的一段」把 <c>ns:scope:key</c> 落根单元 —— 两个 API 载体不同、跨 API 不互通，禁止混用。
        /// </summary>
        public IStateTransaction BeginTransaction(string? scope = null)
        {
            ThrowIfDisposed();

            // scope 事务定向到 scope 分区存储（与 GetOrCreateScope 隔离语义一致）；无 scope 落根存储。
            var cell = string.IsNullOrWhiteSpace(scope)
                ? Cell
                : ((StateStore)GetOrCreateScope(scope)).Cell;

            return new StateTransaction(cell, _hub, scope);
        }

        public IStateSubscriptionHub Subscriptions => _hub;

        public IScopeLifecycle Scopes
            => _scopeLifecycle ?? throw new InvalidOperationException("生命周期 Provider 未注册：IScopeLifecycle（StateCenter 装配顺序错误，请在 StateCenterFactory 注册）");

        public ICompositionLifecycle Composition
            => _compositionLifecycle ?? throw new InvalidOperationException("生命周期 Provider 未注册：ICompositionLifecycle（StateCenter 装配顺序错误，请在 StateCenterFactory 注册）");

        public IContainerLifecycle Containers
            => _containerLifecycle ?? throw new InvalidOperationException("生命周期 Provider 未注册：IContainerLifecycle（StateCenter 装配顺序错误，请在 StateCenterFactory 注册）");

        public void RegisterScopeLifecycle(IScopeLifecycle scopeLifecycle)
        {
            _scopeLifecycle = scopeLifecycle ?? throw new ArgumentNullException(nameof(scopeLifecycle));
        }

        public void RegisterCompositionLifecycle(ICompositionLifecycle compositionLifecycle)
        {
            _compositionLifecycle = compositionLifecycle ?? throw new ArgumentNullException(nameof(compositionLifecycle));
        }

        public void RegisterContainerLifecycle(IContainerLifecycle containerLifecycle)
        {
            _containerLifecycle = containerLifecycle ?? throw new ArgumentNullException(nameof(containerLifecycle));
        }

        public TState? Read<TState>(StateKey key)
        {
            ThrowIfDisposed();
            return _root.Get<TState>(key.FullKey, DataTier.Session);
        }

        /// <summary>按 StateKey 读状态（指定存储层）。</summary>
        public TState? Read<TState>(StateKey key, StorageLayer layer)
        {
            ThrowIfDisposed();
            return _root.Get<TState>(key.FullKey, layer.ToTier());
        }

        public void Write<TState>(StateKey key, TState value, string? source = null)
        {
            Write(key, value, StorageLayer.Session, source);
        }

        /// <summary>非事务直接写（指定存储层）。</summary>
        public void Write<TState>(StateKey key, TState value, StorageLayer layer, string? source = null)
        {
            ThrowIfDisposed();

            // 广播分级（Transient 隔离）：Transient 层为作用域内瞬态（写线程本地、数量多、无需逐 key 投影）。
            // 写侧只做静默持久化（SetQuiet：不触发变更通知），且不进全局 hub（不逐 key Publish）；
            // 投影方在边界读取汇总快照而非逐 key 广播，从根源消除「写线程被瞬态订阅/广播焊死」。
            // Session/Config（持久/跨轮）保持原两级广播路径（可经装配 IPublishDispatcher 出队解耦）。
            if (layer == StorageLayer.Transient)
            {
                _root.SetQuiet(key.FullKey, value, DataTier.Transient);
                return;
            }

            using (StateWriteOrder.Enter(_hub, key))
            {
                _root.Set(key.FullKey, value, layer.ToTier());
                _hub.Publish(key, value, source);
            }
        }

        /// <summary>
        /// 进程退出唯一释放点：Composition.AppShutdown() → Actor 关闭 → 订阅面/存储视图解绑。
        /// <para>纪律（F-40）：三段<b>各自隔离</b> —— 任一阶段失败不得阻断后续阶段（原实现中
        /// Composition 段未包裹：抛错即跳过 hub 与 scope 分区释放，且 <c>_disposed</c> 已置位 ⇒ 永久泄漏）。</para>
        /// <para>本方法<b>承诺不抛</b>：进程退出语义下释放失败仅跳过（资源由进程退出回收），
        /// 但失败/跳过逐条落一行可见输出（固定前缀 <c>[statecenter.shutdown_failed]</c>），不再有静默跳过。</para>
        /// </summary>
        public void Shutdown() => Shutdown(null);

        private int _shutdownFailureCount;
        private int _shutdownTimeoutCount;

        /// <summary>关停期失败段数（内层账对外的读出口：与外层停机账同一本账，0 = 全部释放成功）。</summary>
        public int ShutdownFailureCount => Volatile.Read(ref _shutdownFailureCount);

        /// <summary>关停期有界等待超时段数（&gt; 0 表示有段落在上限内没结束、已放行后续释放）。</summary>
        public int ShutdownTimeoutCount => Volatile.Read(ref _shutdownTimeoutCount);

        /// <param name="actorStopTimeout">
        /// Actor 关闭的有界等待（P3）：null = 保持既有无限等待；有值时超时记一条
        /// <c>[statecenter.shutdown_timeout]</c> 并继续（不静默放行）。等待期间本方法不持任何锁。
        /// </param>
        public void Shutdown(TimeSpan? actorStopTimeout)
        {
            if (_disposed) return;
            _disposed = true;

            // ① 组合生命周期（唯一释放点：内部调用 Composition.AppShutdown()）
            //    未注册不是「无需释放」而是装配顺序错误：与 Composition getter 同判据，落一行可见输出。
            var composition = _compositionLifecycle;
            if (composition is null)
            {
                RecordShutdownFailure(
                    "composition",
                    "生命周期 Provider 未注册：ICompositionLifecycle（StateCenter 装配顺序错误，请在 StateCenterFactory 注册）");
            }
            else
            {
                try
                {
                    composition.AppShutdown();
                }
                catch (Exception ex)
                {
                    RecordShutdownFailure("composition", ex.Message);
                }
            }

            // ② Actor 资源释放（Shutdown 未关闭 Actor 属原实现遗漏）。
            //    P3：可给一个有界等待；超时记事实并放行后续释放，不再无限阻塞 UI 线程。
            try
            {
                var stop = _orchestrator.ShutdownAllActorsAsync();
                if (actorStopTimeout is { } timeout && !stop.Wait(timeout))
                {
                    RecordShutdownTimeout("actors", timeout);
                    // 放行不等于假装成功：超时后若最终失败，仍进同一本账。
                    _ = stop.ContinueWith(
                        static (task, state) => ((StateCenter)state!).RecordShutdownFailure(
                            "actors",
                            "超时后仍未结束：" + OneLine(task.Exception?.GetBaseException().Message ?? "unknown")),
                        this,
                        TaskContinuationOptions.OnlyOnFaulted);
                }
                else
                {
                    stop.GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                RecordShutdownFailure("actors", ex.Message);
            }

            // ③ 订阅面与存储视图解绑（F-49）：hub 与各 StateStore 对 cell 的变更订阅必须解绑，
            //    否则停机后 cell 仍持有 handler（写路径继续回调已停机中心）。
            //    逐项隔离：一项失败不跳过其余，也不空吞（失败进同一本账）。
            TryDispose("subscriptions.global-store", _globalStore.Dispose);
            lock (_scopeGate)
            {
                foreach (var entry in _scopeStores.ToArray())
                {
                    if (entry.Value is StateStore stateStore)
                        TryDispose($"subscriptions.scope-store[{entry.Key}]", stateStore.Dispose);
                }
                _scopeStores.Clear();
            }
            TryDispose("subscriptions.root-view", () => _rootView?.Dispose());
            _rootView = null;
            TryDispose("subscriptions.hub", _hub.Dispose);
        }

        // ── IStateManager（scope 分区） ──

        ShareStateStore IStateManager.CreateScope(string scopeName) => GetOrCreateScope(scopeName);

        ShareStateStore? IStateManager.GetScope(string scopeName)
            => _scopeStores.TryGetValue(scopeName, out var store) ? store : null;

        bool IStateManager.ReleaseScope(string scopeName)
        {
            if (string.IsNullOrWhiteSpace(scopeName))
                return false;

            lock (_scopeGate)
            {
                if (!_scopeStores.TryRemove(scopeName, out var removed))
                    return false;

                // 在同一临界区内退订，避免旧 store 尚未断链时并发重建造成短暂双订阅。
                // Dispose 只解绑事件与契约视图，不删除 cell 数据；异常向调用方可见，字典项已移除。
                if (removed is StateStore stateStore)
                    stateStore.Dispose();
                return true;
            }
        }

        IReadOnlyCollection<string> IStateManager.GetScopeNames()
            => _scopeStores.Keys.ToArray();

        // ── IStateOrchestrator（Actor，保留） ──

        public ShareStateStore Store => _orchestrator.Store;

        public void RegisterActor(IStateActor actor) => _orchestrator.RegisterActor(actor);

        public IStateActor? GetActor(string name) => _orchestrator.GetActor(name);

        public Task<PipelineResult> ExecutePipelineAsync(ExecutionPipeline pipeline)
            => _orchestrator.ExecutePipelineAsync(pipeline);

        public Task InitializeAllActorsAsync() => _orchestrator.InitializeAllActorsAsync();

        public Task ShutdownAllActorsAsync() => _orchestrator.ShutdownAllActorsAsync();

        public void Reset() => _orchestrator.Reset();

        // ── IDisposable ──

        public void Dispose() => Shutdown();

        /// <summary>关停期失败/跳过的唯一可见出口：固定前缀 + 单行 key=value（前缀即登记键）。</summary>
        private void RecordShutdownFailure(string stage, string error)
        {
            Interlocked.Increment(ref _shutdownFailureCount);
            // 本层不引日志框架（R-DC2/G2：不引语言栈与宿主设施），用 BCL 可见行承接「不静默」。
            // 升级条件：Core 获得结构化日志出口后，只改这一处（换成出口调用），并把这个 reserved 键转 active。
            Console.Error.WriteLine(
                $"[statecenter.shutdown_failed] stage={stage} error=\"{OneLine(error)}\"");
        }

        /// <summary>有界等待超时（P3）：与失败分开记，明确「没结束但已放行」，不混进异常口径。</summary>
        private void RecordShutdownTimeout(string stage, TimeSpan timeout)
        {
            Interlocked.Increment(ref _shutdownTimeoutCount);
            Console.Error.WriteLine(
                $"[statecenter.shutdown_timeout] stage={stage} timeoutMs={(long)timeout.TotalMilliseconds}"
                + " error=\"有界等待未结束，已放行后续释放\"");
        }

        /// <summary>逐项隔离的释放：单项失败登记进同一本账，不影响其余项、不空吞。</summary>
        private void TryDispose(string stage, Action dispose)
        {
            try
            {
                dispose();
            }
            catch (Exception ex)
            {
                RecordShutdownFailure(stage, ex.Message);
            }
        }

        /// <summary>受控单行：异常消息可能带换行，落日志前压平，保证一行一条、可 grep。</summary>
        private static string OneLine(string text) => (text ?? string.Empty).ReplaceLineEndings(" ");

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(StateCenter));
        }
    }
}
