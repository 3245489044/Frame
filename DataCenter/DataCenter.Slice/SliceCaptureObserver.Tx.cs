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
        state.TxCommitId = NextCommitId(state);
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
            Flush(state);

            if (DdlChanged(state, force: true))
            {
                AppendDrafts(state, new[]
                {
                    new ChangeDraft("*", "sqlite_master", ChangeOp.Ddl, state.MasterDigest, 0, DateTimeOffset.UtcNow),
                }, CommitKind.Ddl);
            }

            var commitId = state.TxCommitId;
            var lo = state.TxSeqLo;
            var hi = state.TxSeqHi;
            state.TxOpen = false;

            if (commitId is not null && lo > 0 && hi >= lo)
            {
                state.Store.AppendCommit(new CommitRecord(
                    commitId,
                    lo,
                    hi,
                    DateTimeOffset.UtcNow,
                    _cause.CurrentCauseJson(),
                    null,
                    state.TxKind));
                state.LastCommitId = commitId;
                state.CommitCount++;
            }

            FlushRefs(state);
            MaybeAnchor(state);

            state.TxCommitId = null;
            state.TxSeqLo = 0;
            state.TxSeqHi = 0;
            state.TxKind = CommitKind.Normal;
        }
        catch (Exception ex)
        {
            state.TxOpen = false;
            if (_mode == SliceMode.Enforce) throw;
            ReportFailure(state, ex);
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
            if (_mode == SliceMode.Enforce) throw;
            ReportFailure(state, ex);
            return false;
        }
    }
}
