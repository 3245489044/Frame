using System.Data.Common;
using Share.DataSlice;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace DataCenter.Slice;

/// <summary>捕获适配（提交/引用段）：一事务 = 一提交；ref 单写点。</summary>
public sealed partial class SliceCaptureObserver
{
    private readonly object _refSync = new();
    private readonly Dictionary<string, List<(string Scope, string Name)>> _refQueues = new(StringComparer.OrdinalIgnoreCase);

    private static string NormalizeSourceKey(string sourceKey)
        => SqliteSourceKey.Normalize(sourceKey);

    public void OnTransactionOpened(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (!_sources.TryGetValue(NormalizeSourceKey(sourceKey), out var state)) return;
        if (state.CaptureSuspended) return;
        state.TxOpen = true;
        state.TxCommitOrdinal = state.Store.ReserveCommitOrdinal();
        state.TxCommitId = SliceCommitId.For(state.Key, state.TxCommitOrdinal);
        state.LastAttemptCommitId = state.TxCommitId;
        state.TxSeqLo = 0;
        state.TxSeqHi = 0;
        state.TxKind = CommitKind.Normal;
        state.TxRowKeysBefore = new Dictionary<(string Table, long RowId), string>(state.RowKeys);
        state.TxMasterDigestBefore = state.MasterDigest;
    }

    public void OnTransactionIdle(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (!_sources.TryGetValue(NormalizeSourceKey(sourceKey), out var state)) return;

        // 旧宿主只有 Idle、没有 commit/rollback 结果。有本事务账本行时可由持久化存在性可靠判定：
        // 随业务提交的行仍在 ⇒ 已提交；已随回滚消失 ⇒ 已回滚。查询失败或本无变更/引用时不得猜测。
        if (state.TxCommitId is not null && state.TxSeqLo > 0 && state.TxSeqHi >= state.TxSeqLo)
        {
            long count;
            try
            {
                count = state.Store.CountChangesForCommit(state.TxCommitId);
            }
            catch (Exception ex)
            {
                SuspendUnknownTransaction(state, "legacy-idle-probe-failed", ex);
                return;
            }

            if (count > 0)
            {
                OnTransactionCompleted(sourceKey, connection, WriteTransactionResult.Committed);
                return;
            }

            OnTransactionCompleted(sourceKey, connection, WriteTransactionResult.RolledBack);
            return;
        }

        if (HasPendingRefsOrDrafts(state))
        {
            SuspendUnknownTransaction(state, "legacy-idle-result-unknown", null);
            return;
        }

        // 空事务没有需要补写的事实；只清理内存与序号高水位，不伪造 commit/ref，也不恢复或推进 DDL 摘要。
        state.Store.EnsureCommitOrdinalAtLeast(state.TxCommitOrdinal);
        ResetTransaction(state);
    }

    private static bool HasPendingRefsOrDrafts(SourceState state)
    {
        lock (state.Sync)
        {
            if (state.Pending.Count > 0 || state.FlushFailures > 0) return true;
        }

        lock (_refSync) return _refQueues.TryGetValue(state.Key, out var queue) && queue.Count > 0;
    }

    private void SuspendUnknownTransaction(SourceState state, string code, Exception? error)
    {
        state.CaptureSuspended = true;
        SliceDiagnostics.Report(code, error, state.Key, state.TxCommitId,
            detail: "旧宿主未提供事务结果，且无法由持久化账本行判定；已停止该源后续捕获，避免伪造提交或回滚。");
        ResetTransaction(state);
    }

    public void OnTransactionCompleted(string sourceKey, DbConnection connection, WriteTransactionResult result)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        var normalized = NormalizeSourceKey(sourceKey);
        if (!_sources.TryGetValue(normalized, out var state)) return;
        if (state.CaptureSuspended) return;

        var committed = result == WriteTransactionResult.Committed;
        if (!committed)
        {
            DiscardTransaction(state);
            return;
        }

        try
        {
            // 账本行已随业务事务提交；此处只补提交事实/引用/锚点，绝不能再 Flush 旧 pending 或独立提交业务变更。
            var cause = _cause.CurrentCause();
            var commitId = state.TxCommitId;
            var lo = state.TxSeqLo;
            var hi = state.TxSeqHi;
            var kind = state.TxKind;
            var previousMasterDigest = state.MasterDigest;
            try
            {
                var ddlDrafts = new List<ChangeDraft>();
                if (TryAddDdlDraft(state, force: true, ddlDrafts))
                {
                    // 已提交后才发现的 DDL 只能作为新的 autocommit 修复批，不能挂到旧业务事务区间。
                    AppendDrafts(state, ddlDrafts, CommitKind.Ddl, cause, deferForOpenTransaction: false);
                }
            }
            catch
            {
                state.MasterDigest = previousMasterDigest;
                throw;
            }

            if (commitId is not null && lo > 0 && hi >= lo)
            {
                // 提交行在业务 commit 成功后写入，使用同连接的新 autocommit 批；失败不得回滚/补写业务变更。
                AppendCommitRow(state, commitId, lo, hi, kind);
                state.LastCommitId = commitId;
                state.CommitCount++;
            }

            FlushRefs(state);
            TryAnchor(state);
        }
        catch (Exception ex)
        {
            if (!HandleCaptureFailure(state, state.Key, ex, "capture-error")) throw;
        }
        finally
        {
            ResetTransaction(state);
        }
    }

    private static void ResetTransaction(SourceState state)
    {
        state.TxOpen = false;
        state.TxCommitId = null;
        state.TxCommitOrdinal = 0;
        state.TxSeqLo = 0;
        state.TxSeqHi = 0;
        state.TxKind = CommitKind.Normal;
        state.TxRowKeysBefore = null;
        state.TxMasterDigestBefore = null;
    }

    private void DiscardTransaction(SourceState state)
    {
        lock (state.Sync)
        {
            state.Pending.Clear();
            if (state.TxRowKeysBefore is not null)
            {
                state.RowKeys.Clear();
                foreach (var pair in state.TxRowKeysBefore) state.RowKeys[pair.Key] = pair.Value;
            }
        }
        state.Appender.ResetBulkWatermarksAfterRollback();
        if (state.TxMasterDigestBefore is not null) state.MasterDigest = state.TxMasterDigestBefore;
        // 序号分配随业务事务回滚后，必须在新 autocommit 中补齐高水位；只动 slice_meta，不补任何业务/提交/head 行。
        state.Store.EnsureCommitOrdinalAtLeast(state.TxCommitOrdinal);
        lock (_refSync) _refQueues.Remove(state.Key);
        ResetTransaction(state);
    }

    private void AppendCommitRow(SourceState state, string commitId, long seqLo, long seqHi, CommitKind kind)
    {
        var cause = _cause.CurrentCause();
        var record = new CommitRecord(commitId, seqLo, seqHi, DateTimeOffset.UtcNow, cause?.Json, null, kind);
        try
        {
            state.Appender.AppendCommit(record);
        }
        catch (Exception first)
        {
            SliceDiagnostics.Report("commit-row-retry", first, state.Key, commitId);
            state.Appender.AppendCommit(record);
        }
    }

    /// <summary>登记主源命名引用（兼容旧调用；多源场景应使用带 sourceKey 的重载）。</summary>
    public void Mark(string scope, string name)
    {
        if (_disposed || _mode == SliceMode.Off || _sources.IsEmpty) return;
        var primary = _sources.Keys.First();
        Mark(primary, scope, name);
    }

    /// <summary>登记指定源的命名切片引用（只入该源队列，禁止串库）。</summary>
    public void Mark(string sourceKey, string scope, string name)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (string.IsNullOrWhiteSpace(sourceKey) || string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(name)) return;

        var key = ResolveSource(sourceKey)?.Key ?? NormalizeSourceKey(sourceKey);
        lock (_refSync)
        {
            if (!_refQueues.TryGetValue(key, out var queue)) _refQueues[key] = queue = new List<(string, string)>();
            queue.Add((scope, name));
        }
    }

    /// <summary>按声明路径或实际规范键解析已打开源（相对声明在非仓库 CWD 下也能命中）。</summary>
    private SourceState? ResolveSource(string sourceKey)
    {
        var normalized = NormalizeSourceKey(sourceKey);
        if (_sources.TryGetValue(normalized, out var exact)) return exact;

        var declared = sourceKey.Trim().Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        return _sources.Values.FirstOrDefault(state =>
            state.Key.EndsWith(Path.DirectorySeparatorChar + declared, StringComparison.OrdinalIgnoreCase)
            || state.Key.Equals(declared, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>主动补写引用（sourceKey 与宿主使用同一规范化键；shadow 下失败不阻断）。</summary>
    public bool TryFlushRefs(string sourceKey)
    {
        if (_disposed || _mode == SliceMode.Off) return false;
        var state = ResolveSource(sourceKey);
        if (state is null || state.CaptureSuspended) return false;
        try
        {
            FlushRefs(state);
            return true;
        }
        catch (Exception ex)
        {
            if (!HandleCaptureFailure(state, state.Key, ex, "capture-error")) throw;
            return false;
        }
    }
}
