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
    private readonly Func<string, bool> _inScope;
    private readonly ConcurrentDictionary<string, SourceState> _sources = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<bool> HookSupported = new(ProbeHook, LazyThreadSafetyMode.ExecutionAndPublication);
    private bool _disposed;

    public SliceCaptureObserver(
        SliceMode mode,
        int bulkRowThreshold = 500,
        int anchorEveryN = 1000,
        ISliceCauseSource? cause = null,
        Func<string, bool>? inScope = null)
    {
        _mode = mode;
        _bulkRowThreshold = bulkRowThreshold <= 0 ? 500 : bulkRowThreshold;
        _anchorEveryN = anchorEveryN <= 0 ? 1000 : anchorEveryN;
        _cause = cause ?? NullSliceCauseSource.Instance;
        _inScope = inScope ?? (_ => true);
    }

    public IReadOnlyCollection<string> AttachedSources => _sources.Keys.ToList();

    public void OnOpened(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (connection is not SQLiteConnection conn) return;
        if (!_inScope(sourceKey)) return;

        if (!HookSupported.Value)
        {
            SliceDiagnostics.Report("hook-unsupported", null, sourceKey);
            return;
        }

        try
        {
            SliceSchema.Ensure(conn);
            var state = new SourceState(sourceKey, conn);
            state.MasterDigest = ComputeMasterDigest(conn);
            state.Handler = SubscribeUpdate(conn, (_, e) => OnRowUpdated(state, e));
            _sources[sourceKey] = state;
        }
        catch (Exception ex)
        {
            SliceDiagnostics.Report("open-failed", ex, sourceKey);
            if (_mode == SliceMode.Enforce) throw;
        }
    }

    public void AfterStatement(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (!_sources.TryGetValue(sourceKey, out var state)) return;

        try
        {
            Flush(state);
        }
        catch (Exception ex)
        {
            if (_mode == SliceMode.Enforce) throw;
            ReportFailure(state, ex);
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
        if (_disposed) return;
        lock (state.Sync)
        {
            var table = args.Table;
            if (string.IsNullOrWhiteSpace(table) || SliceSchema.IsSliceTable(table)) return;
            state.Pending.Add((table, args.RowId));
        }
    }
}
