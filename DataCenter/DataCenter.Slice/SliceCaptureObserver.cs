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
    private readonly CommitFaceRegistry? _commitFaces;
    private readonly bool _probeOnly;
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
        CommitFaceRegistry? commitFaces = null,
        bool probeOnly = false)
    {
        _mode = mode;
        _commitFaces = commitFaces;
        _probeOnly = probeOnly;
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

            // R2 合规探针：未登记提交面 ⇒ 计数 + 诊断，不写主账（禁把「未捕获」当「没有变更」）。
            if (_commitFaces is not null && !_commitFaces.IsRegistered(table))
            {
                if (state.UnregisteredTables.Add(table))
                {
                    SliceDiagnostics.Report("unregistered-write", null, state.Key, detail: table);
                }

                // 回调节点只入队（禁回调内写库）：覆盖缺口在 AfterStatement → Flush 阶段落 slice_gap。
                state.UnregisteredPending.Add(table);
                return;
            }

            state.Pending.Add(new PendingRow(table, args.RowId, MapOp(args.Event)));
        }
    }

    /// <summary>驱动操作类型 → 变更操作（唯一映射；未知类型 fail-fast，禁静默归为 Update）。</summary>
    private static ChangeOp MapOp(UpdateEvent driverOp) => driverOp switch
    {
        UpdateEvent.Insert => ChangeOp.Insert,
        UpdateEvent.Update => ChangeOp.Update,
        UpdateEvent.Delete => ChangeOp.Delete,
        _ => throw new ArgumentOutOfRangeException(
            nameof(driverOp), driverOp, "未知的 SQLite 驱动操作类型（禁猜测历史）。"),
    };
}
