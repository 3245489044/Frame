using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;
using Operation.DataStoreDriven.Abstractions;
using UniversalWorkflowFramework.Storage;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Operation.DataStoreDriven.Sqlite;

/// <summary>
/// 单库单写通道 host（Modules.Threading 版，S3/S4 语义，由原 DataManage <c>SqliteWriteChannel</c> 移植并 IoC 化）。
/// 原 <c>SqliteWriteChannel</c> 为 DataManage 静态宿主并 import Modules.Threading（低层反向进口并发框架）；
/// 现作为 DataManage 端口 <see cref="ISqliteWriteHost"/> 的实现由本模块（DataStoreDriven 组合根）提供并注入，
/// 使低层 DataManage 只依赖抽象端口、不再 import Threading（依赖倒置）。
/// <list type="bullet">
/// <item>每个归一化库文件配一个<b>专用单写 worker 线程 + 常驻写连接</b>（<see cref="SingleWriterActor{TResource}"/>）。</item>
/// <item>单条写 <see cref="RunWrite(string,Action{SqliteConnection},int,CancellationToken)"/>：提交到 worker（其线程 autocommit），有在途事务先等其结束。</item>
/// <item>事务：经 <see cref="GetOrCreate"/> 的 <see cref="ISqliteWriteEntry"/> 在 worker 上打开并保持到 Commit。</item>
/// </list>
/// 本 host 需与 SqlitePersistenceStore（事务）共用同一实例，使 SqliteChannelSession（节点写）与其共享同一 agent.db 写权。
/// </summary>
public sealed class ThreadingSqliteWriteHost : ISqliteWriteHost, IDisposable
{
    /// <summary>等在途事务结束的有界窗口（须 &gt; 单个合理事务时长）。超时即抛带「在途事务 owner/线程/打开时刻」的异常快速失败
    /// （按 execution_failure 归类）。internal 非 readonly 供故障注入测试收缩验证。</summary>
    internal static TimeSpan TxIdleWaitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 单条写工作项的执行上限（= 调用方等待上限）。与 <see cref="TxIdleWaitTimeout"/> 同口径：
    /// 有界性属框架义务——worker 不返回时调用方必须能脱身并留下结构化诊断（当前项/队列深度），
    /// 而不是把整条命令链拖成永久挂起。
    /// </summary>
    internal static TimeSpan WriteExecutionTimeout = TimeSpan.FromSeconds(30);

    /// <summary>进程级共享单写 host（等价旧 DataManage 全局静态 SqliteWriteChannel 语义）：不同装配路径
    /// （PersistenceProviderFactory 骨干 / DataStoreProviderFactory 节点通道）默认共用同一实例，
    /// 保证同一 agent.db 始终经同一单写写权。真正组合根可用 <see cref="ISqliteWriteHost"/> 注入自定义实例覆盖。</summary>
    public static ThreadingSqliteWriteHost Shared { get; } = new();

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<IWriteConnectionObserver> _observers;

    /// <summary>无观察者的默认实例（<see cref="Shared"/> 与既有装配路径的默认形态）。</summary>
    public ThreadingSqliteWriteHost()
        : this(Array.Empty<IWriteConnectionObserver>())
    {
    }

    /// <summary>组合根注入写连接观察者（构造函数注入，禁静态槽）。观察者失败按自身档位处置（shadow 不阻断业务写）。</summary>
    public ThreadingSqliteWriteHost(IReadOnlyList<IWriteConnectionObserver> observers)
    {
        _observers = observers ?? Array.Empty<IWriteConnectionObserver>();
    }

    /// <summary>取/建库级写通道条目（端口视角）—— 与 <see cref="GetEntry"/> 同义，保留端口入口。</summary>
    public ISqliteWriteEntry GetOrCreate(string connectionString) => GetEntry(connectionString);

    /// <summary>卸载指定库的写通道（停 worker、释放常驻写连接、移除条目）。测试/关闭用：释放后再次写入会重建。</summary>
    public void Release(string connectionString)
    {
        var key = SqliteSourceKey.Normalize(connectionString);
        if (!_entries.TryRemove(key, out var entry)) return;
        try
        {
            entry.Actor.Stop();
        }
        catch (Exception ex)
        {
            // F4.4：释放失败（仍有 reader/WAL 锁）必须可见，不能静默导致下次启动文件锁残留。
            StorageConsistencyEvents.Report(StorageConsistencyEvents.ReleaseFailed, new
            {
                op = "release",
                db = key,
                error = ex.Message,
            });
        }
    }

    /// <summary>当前已建条目库路径。</summary>
    public IEnumerable<string> ActiveLibraries() => _entries.Keys;

    private Entry GetEntry(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var key = SqliteSourceKey.Normalize(connectionString);
        return _entries.GetOrAdd(key, _ => CreateEntry(connectionString));
    }

    private Entry CreateEntry(string connectionString)
    {
        var sourceKey = SqliteSourceKey.Normalize(connectionString);
        var actor = new SingleWriterActor<SQLiteConnection>(
            create: () => OpenWriteConnection(connectionString, sourceKey),
            name: "sqlite-writer:" + Path.GetFileName(sourceKey),
            dispose: conn =>
            {
                try { conn.Dispose(); }
                catch (Exception ex)
                {
                    // F4.4：常驻写连接释放失败须可见（否则文件锁残留，表现为下次启动打不开库）。
                    StorageConsistencyEvents.Report(StorageConsistencyEvents.ReleaseFailed, new
                    {
                        op = "dispose",
                        db = sourceKey,
                        error = ex.Message,
                    });
                }
            },
            callerWaitTimeout: WriteExecutionTimeout);
        actor.Start();
        return new Entry { ConnectionString = connectionString, Actor = actor, Observers = _observers, SourceKey = sourceKey };
    }

    /// <summary>在 worker 线程上打开常驻写连接并初始化（WAL + busy_timeout，幂等语义 = 每次新建即设好）。
    /// 打开完成后通知观察者（唯一通知点；观察者不得在此之外订阅驱动回调）。</summary>
    private SQLiteConnection OpenWriteConnection(string connectionString, string sourceKey)
    {
        var conn = new SQLiteConnection(connectionString);
        conn.Open();
        using (var busy = conn.CreateCommand()) { busy.CommandText = "PRAGMA busy_timeout = 5000;"; busy.ExecuteNonQuery(); }
        using (var wal = conn.CreateCommand()) { wal.CommandText = "PRAGMA journal_mode = WAL;"; wal.ExecuteNonQuery(); }
        foreach (var observer in _observers)
        {
            observer.OnOpened(sourceKey, conn);
        }

        return conn;
    }

    /// <summary>等在途事务结束：worker 自身线程重入走内联；非 worker 才需等在途事务收尾（超时快速失败带 owner 自证）。</summary>
    private void WaitTxIdle(Entry entry, TimeSpan? waitTimeout = null)
    {
        if (entry.Actor.IsCurrentWorker) return;
        var timeout = waitTimeout is { } t && t > TimeSpan.Zero ? t : TxIdleWaitTimeout;
        lock (entry.Sync)
        {
            if (!entry.TxOpen) return;
            var start = Stopwatch.GetTimestamp();
            while (entry.TxOpen)
            {
                var elapsedMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= timeout.TotalMilliseconds) break;
                Monitor.Wait(entry.Sync, Math.Max(1, (int)(timeout.TotalMilliseconds - elapsedMs)));
            }
            if (entry.TxOpen)
            {
                var openMs = entry.TxOpenedAtTicks == 0
                    ? 0.0
                    : (Stopwatch.GetTimestamp() - entry.TxOpenedAtTicks) * 1000.0 / Stopwatch.Frequency;
                throw new TimeoutException(
                    $"ThreadingSqliteWriteHost: 在途事务未在 {timeout.TotalSeconds:0.0}s 内收尾（owner={entry.TxOwner ?? "<unknown>"}, " +
                    $"openThread={entry.TxOwnerThreadId}, openMs={openMs:0}），单条写等待超时——疑似事务门遗漏 MarkTxIdle，按 execution_failure 归类，不静默挂起。");
            }
        }
    }

    public void RunWrite(string connectionString, Action<SQLiteConnection> action,
        int timeoutMs = 5000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var entry = GetEntry(connectionString);
        // F4.3：timeoutMs 真正生效（不再「声明但忽略」）；≤0 回退默认事务门等待。
        WaitTxIdle(entry, timeoutMs > 0 ? TimeSpan.FromMilliseconds(timeoutMs) : null);
        // 观察者接缝：autocommit 写与 Entry.Execute 同形通知（否则写链存在第四入口，切面漏捕获）。
        entry.Actor.Execute(c => entry.RunObserved(c, action), cancellationToken, "autocommit-write");
    }

    public T RunWrite<T>(string connectionString, Func<SQLiteConnection, T> action,
        int timeoutMs = 5000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var entry = GetEntry(connectionString);
        WaitTxIdle(entry, timeoutMs > 0 ? TimeSpan.FromMilliseconds(timeoutMs) : null);
        return entry.Actor.Execute(c => entry.RunObserved(c, action), cancellationToken, "autocommit-write");
    }

    /// <summary>
    /// 读面执行（F4/ERR-13）：**不占写权、不等事务门**，走 WAL 只读连接。
    /// <para>读取原语单源 = <see cref="SqliteRelate.DataUniversal.SetReadConnect"/>（与 <c>SqliteChannelSession</c> 读面同一实现）。</para>
    /// </summary>
    public T RunRead<T>(string connectionString, Func<SQLiteConnection, T> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        using var conn = SqliteRelate.DataUniversal.SetReadConnect(connectionString);
        return action(conn);
    }

    /// <summary>释放全部库级写通道（停 worker）。关闭用。</summary>
    public void Dispose()
    {
        foreach (var kv in _entries)
        {
            try { kv.Value.Actor.Stop(); }
            catch (Exception ex)
            {
                // F4.4：关闭期释放失败须可见（文件锁残留 → 下次启动失败）。
                StorageConsistencyEvents.Report(StorageConsistencyEvents.ReleaseFailed, new
                {
                    op = "dispose-all",
                    db = kv.Key,
                    error = ex.Message,
                });
            }
        }
        _entries.Clear();
    }

    /// <summary>库级写通道条目（实现 DataManage 端口 <see cref="ISqliteWriteEntry"/>）：单写 actor + 事务门。</summary>
    internal sealed class Entry : ISqliteTransactionFinishEntry
    {
        public required string ConnectionString { get; init; }
        public required SingleWriterActor<SQLiteConnection> Actor { get; init; }

        /// <summary>写连接观察者（构造注入；空集 = 无观察者）。</summary>
        public IReadOnlyList<IWriteConnectionObserver> Observers { get; init; } = Array.Empty<IWriteConnectionObserver>();

        /// <summary>归一化库路径（观察者用于按源分实例）。</summary>
        public string SourceKey { get; init; } = string.Empty;

        /// <summary>事务门：TxOpen 置位期间，单条 autocommit 写须等待（避免混入在途事务）。</summary>
        public readonly object Sync = new();
        public bool TxOpen;
        // ---- 在途事务 owner 自证（防永久等待诊断，S4）：MarkTxOpen 时登记、MarkTxIdle 清除；WaitTxIdle 超时报告复用。----
        public string? TxOwner;          // 打开者标签（缺省登记当前线程名）
        public int TxOwnerThreadId;      // 打开线程
        public long TxOpenedAtTicks;     // 打开时刻（Stopwatch 时间戳）

        // 事务门通知去重：打开通知在首个语句执行时补发（此时连接可用），清除通知在 MarkTxIdle 收敛。
        private bool _txOpenNotified;
        private volatile SQLiteConnection? _lastConnection;

        public bool IsCurrentWorker => Actor.IsCurrentWorker;

        public void Execute(Action<SQLiteConnection> action, CancellationToken cancellationToken = default)
            => Actor.Execute(c => RunObserved(c, action), cancellationToken);

        public void ExecuteTransactionFinish(Action<SQLiteConnection> action)
            => Actor.Execute(c => RunWithoutAfterStatement(c, action));

        public T Execute<T>(Func<SQLiteConnection, T> action, CancellationToken cancellationToken = default)
            => Actor.Execute(c => RunObserved(c, action), cancellationToken);

        public Task ExecuteAsync(Action<SQLiteConnection> action, CancellationToken cancellationToken = default)
            => Actor.ExecuteAsync(c => RunObserved(c, action), cancellationToken);

        public Task ExecuteTransactionFinishAsync(Action<SQLiteConnection> action)
            => Actor.ExecuteAsync(c => RunWithoutAfterStatement(c, action));

        private static void RunWithoutAfterStatement(SQLiteConnection connection, Action<SQLiteConnection> body)
            => body(connection);

        /// <summary>观察者接缝的唯一实现：打开通知 → 执行体 → 语句后通知（5 个入口共用，禁逐入口复制）。</summary>
        internal void RunObserved(SQLiteConnection connection, Action<SQLiteConnection> body)
        {
            NotifyOpened(connection);
            body(connection);
            NotifyAfterStatement(connection);
        }

        internal T RunObserved<T>(SQLiteConnection connection, Func<SQLiteConnection, T> body)
        {
            NotifyOpened(connection);
            var result = body(connection);
            NotifyAfterStatement(connection);
            return result;
        }

        public void MarkTxOpen(string? owner = null)
        {
            lock (Sync)
            {
                TxOpen = true;
                TxOwner = string.IsNullOrWhiteSpace(owner) ? $"tx@{Environment.CurrentManagedThreadId}" : owner;
                TxOwnerThreadId = Environment.CurrentManagedThreadId;
                TxOpenedAtTicks = Stopwatch.GetTimestamp();
                _txOpenNotified = false;
            }
        }

        public void MarkTxIdle() => MarkTxFinished(committed: false);

        public void MarkTxFinished(bool committed)
        {
            bool notify;
            lock (Sync)
            {
                TxOpen = false;
                TxOwner = null;
                TxOwnerThreadId = 0;
                TxOpenedAtTicks = 0;
                notify = _txOpenNotified;
                _txOpenNotified = false;
                Monitor.PulseAll(Sync);
            }

            if (!notify) return;
            if (Observers.Count == 0 || _lastConnection is null) return;
            try
            {
                // 提交/回滚后的账本收尾仍排在单写 actor 上；结果必须随通知传递，回滚不得补写提交事实。
                var result = committed ? WriteTransactionResult.Committed : WriteTransactionResult.RolledBack;
                Actor.Execute(c => NotifyCompleted(c, result));
            }
            catch (Exception)
            {
                // 关闭期/释放期：通道已停则不再补发（不得把释放失败升级为业务写失败）。
            }
        }

        internal void NotifyOpened(SQLiteConnection connection)
        {
            _lastConnection = connection;
            bool open;
            lock (Sync)
            {
                open = TxOpen && !_txOpenNotified;
                if (open) _txOpenNotified = true;
            }

            if (!open) return;
            NotifyAll(observer => observer.OnTransactionOpened(SourceKey, connection));
        }

        internal void NotifyAfterStatement(SQLiteConnection connection)
        {
            if (Observers.Count == 0) return;
            NotifyAll(observer => observer.AfterStatement(SourceKey, connection));
        }

        private void NotifyCompleted(SQLiteConnection connection, WriteTransactionResult result)
        {
            NotifyAll(observer => observer.OnTransactionCompleted(SourceKey, connection, result));
        }

        /// <summary>观察者扇出的唯一实现（生命周期 3 点共用；新增观察者接口只改这一处）。</summary>
        private void NotifyAll(Action<IWriteConnectionObserver> notify)
        {
            foreach (var observer in Observers) notify(observer);
        }
    }
}
