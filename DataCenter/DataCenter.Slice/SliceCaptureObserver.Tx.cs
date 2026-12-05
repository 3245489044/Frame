using System.Data.Common;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（提交/引用段）：一事务 = 一提交；ref 单写点。</summary>
public sealed partial class SliceCaptureObserver
{
    private readonly object _refSync = new();
    private readonly List<(string Scope, string Name)> _refQueue = new();

    public void OnTransactionOpened(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (!_sources.TryGetValue(sourceKey, out var state)) return;
        state.TxOpen = true;
        state.TxCommitId = AllocateCommitId(state);
        state.LastAttemptCommitId = state.TxCommitId;
        state.TxSeqLo = 0;
        state.TxSeqHi = 0;
        state.TxKind = CommitKind.Normal;
    }

    public void OnTransactionIdle(string sourceKey, DbConnection connection)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (!_sources.TryGetValue(sourceKey, out var state)) return;

        try
        {
            var cause = _cause.CurrentCause();
            Flush(state);

            var previousMasterDigest = state.MasterDigest;
            try
            {
                var ddlDrafts = new List<ChangeDraft>();
                if (TryAddDdlDraft(state, force: true, ddlDrafts))
                {
                    AppendDrafts(state, ddlDrafts, CommitKind.Ddl, cause);
                }
            }
            catch
            {
                state.MasterDigest = previousMasterDigest;
                throw;
            }

            var commitId = state.TxCommitId;
            var lo = state.TxSeqLo;
            var hi = state.TxSeqHi;

            if (commitId is not null && lo > 0 && hi >= lo)
            {
                // 提交行唯一写入口 = appender；同 id 同内容幂等（重试安全），不同内容抛 commit-id-conflict（见 SliceAppender.AppendCommit）。
                AppendCommitRow(state, commitId, lo, hi, state.TxKind);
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
            // 事务收尾状态无条件复位：失败后残留 TxCommitId/seq 会让下一批误用旧区间。
            state.TxOpen = false;
            state.TxCommitId = null;
            state.TxSeqLo = 0;
            state.TxSeqHi = 0;
            state.TxKind = CommitKind.Normal;
        }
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

    /// <summary>登记命名切片引用（只入队；落库在下一次语句/提交边界，保证与数据同连接单写）。</summary>
    public void Mark(string scope, string name)
    {
        if (_disposed || _mode == SliceMode.Off) return;
        if (string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(name)) return;
        lock (_refSync) { _refQueue.Add((scope, name)); }
    }

    /// <summary>主动补写引用（宿主在边界调用；shadow 下失败不阻断）。</summary>
    public bool TryFlushRefs(string sourceKey)
    {
        if (_disposed || _mode == SliceMode.Off) return false;
        if (!_sources.TryGetValue(sourceKey, out var state)) return false;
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
