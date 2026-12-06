using System.Collections.Concurrent;
using System.Data.Common;
using System.Data.SQLite;
using Share.DataSlice;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace DataCenter.Slice;

/// <summary>
/// 捕获适配：写连接打开 → 订阅驱动行级回调（回调内只入队）→ 语句返回时在调用方事务内 flush。
/// 事务边界由写 host 的事务门通知；DDL 由 sqlite_master 摘要变化识别（一等事件）。
/// </summary>
public sealed partial class SliceCaptureObserver : IWriteConnectionObserver, IDisposable
{
    private readonly SliceMode _mode;
    private readonly int _bulkRowThreshold;
    private readonly int _anchorEveryN;
    private readonly ISliceCauseSource _cause;
    private readonly Func<string, SliceRowShape?>? _rowShape;
    private readonly Func<string, bool> _inScope;
    private readonly Func<string, SliceCaptureMode?>? _capture;
    private readonly bool _rowLedgerByTap;
    private readonly ConcurrentDictionary<string, SourceState> _sources = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<bool> HookSupported = new(ProbeHook, LazyThreadSafetyMode.ExecutionAndPublication);
    private bool _disposed;

    public SliceCaptureObserver(
        SliceMode mode,
        int bulkRowThreshold,
        int anchorEveryN,
        ISliceCauseSource? cause = null,
        Func<string, bool>? inScope = null,
        Func<string, SliceRowShape?>? rowShape = null,
        Func<string, SliceCaptureMode?>? capture = null,
        bool rowLedgerByTap = false)
    {
        _mode = mode;
        _capture = capture;
        _rowLedgerByTap = rowLedgerByTap;
        // 数值唯一来源 = 声明面（Scope.json → SliceDeclaration）；非法值 fail-fast，禁把非法入参洗成默认值。
        _bulkRowThreshold = mode == SliceMode.Off
            ? 0
            : bulkRowThreshold > 0 ? bulkRowThreshold : throw new ArgumentOutOfRangeException(nameof(bulkRowThreshold), bulkRowThreshold, "bulkRowThreshold 必须为正（声明面提供）。");
        _anchorEveryN = mode == SliceMode.Off
            ? 0
            : anchorEveryN > 0 ? anchorEveryN : throw new ArgumentOutOfRangeException(nameof(anchorEveryN), anchorEveryN, "anchorEveryN 必须为正（声明面提供）。");
        _cause = cause ?? NullSliceCauseSource.Instance;
        _inScope = inScope ?? (_ => true);
        _rowShape = rowShape;
    }

    public void OnOpened(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (connection is not SQLiteConnection conn) return;
        sourceKey = NormalizeSourceKey(sourceKey);
        if (!_inScope(sourceKey)) return;

        if (!HookSupported.Value)
        {
            SliceDiagnostics.Report("hook-unsupported", null, sourceKey);
            return;
        }

        try
        {
            SliceSchema.Ensure(conn);
            sourceKey = NormalizeSourceKey(sourceKey);
            var state = new SourceState(sourceKey, conn);
            state.MasterDigest = ComputeMasterDigest(conn);
            state.Handler = SubscribeUpdate(conn, (_, e) => OnRowUpdated(state, e));
            _sources[sourceKey] = state;
        }
        catch (Exception ex)
        {
            if (!HandleCaptureFailure(null, sourceKey, ex, "open-failed")) throw;
        }
    }

    public void AfterStatement(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (!_sources.TryGetValue(NormalizeSourceKey(sourceKey), out var state)) return;
        if (state.CaptureSuspended) return;

        try
        {
            Flush(state);
        }
        catch (Exception ex)
        {
            if (!HandleCaptureFailure(state, state.Key, ex, "capture-error")) throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var state in _sources.Values)
        {
            try
            {
                if (state.Handler is not null) state.Connection.Update -= state.Handler;
            }
            catch (Exception)
            {
                // 连接已释放：无需再解绑。
            }
        }

        _sources.Clear();
    }

    /// <summary>唯一的驱动回调订阅点（门禁 L3 判据载体：全仓恰 1 处）。</summary>
    private static SQLiteUpdateEventHandler SubscribeUpdate(SQLiteConnection connection, SQLiteUpdateEventHandler handler)
    {
        connection.Update += handler;
        return handler;
    }

    private void OnRowUpdated(SourceState state, UpdateEventArgs args)
    {
        if (_disposed || state.CaptureSuspended) return;
        lock (state.Sync)
        {
            var table = args.Table;
            if (string.IsNullOrWhiteSpace(table) || SliceSchema.IsSliceTable(table)) return;

            // 采集策略单源 = 表声明（capture=full|probe|off）；未声明表仍按「未登记写」记缺口。
            // 两轴分离：本判定只回答「这张表进不进账」，全局 RowLedgerByTap（SliceLedger 档）另管主账形态。
            if (_capture is not null)
            {
                var capture = CaptureOf(state, table);
                if (capture == SliceCaptureMode.Off) return;

                if (capture != SliceCaptureMode.Full)
                {
                    // probe = 只做形状探针；null = 未声明表。两者都不写行级主账，但缺口必须可见。
                    var cause = capture == SliceCaptureMode.Probe ? "capture-probe" : "unregistered-write";
                    if (state.UnregisteredTables.Add(table))
                    {
                        SliceDiagnostics.Report(cause, null, state.Key, detail: table);
                    }

                    // 回调节点只入队（禁回调内写库）：cause 在此定值，flush 只读（同一事实只判定一次）。
                    state.UnregisteredPending[table] = cause;
                    return;
                }
            }

            state.Pending.Add(new PendingRow(table, args.RowId, MapOp(args.Event)));
        }
    }

    /// <summary>单表采集策略（每表只求值一次；声明在进程内静态，缓存不引入漂移）。</summary>
    private SliceCaptureMode? CaptureOf(SourceState state, string table)
    {
        if (state.CaptureCache.TryGetValue(table, out var cached)) return cached;
        var value = _capture!(table);
        state.CaptureCache[table] = value;
        return value;
    }

    /// <summary>驱动操作类型 → 变更操作（唯一映射；未知类型 fail-fast，禁静默归为 Update）。</summary>
    private static ChangeOp MapOp(UpdateEventType driverOp) => driverOp switch
    {
        UpdateEventType.Insert => ChangeOp.Insert,
        UpdateEventType.Update => ChangeOp.Update,
        UpdateEventType.Delete => ChangeOp.Delete,
        _ => throw new ArgumentOutOfRangeException(
            nameof(driverOp), driverOp, "未知的 SQLite 驱动操作类型（禁猜测历史）。"),
    };
}
