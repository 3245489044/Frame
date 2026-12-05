using System.Linq;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（落账/锚点/失败可见化段）。</summary>
public sealed partial class SliceCaptureObserver
{
    private const int MaxConsecutiveFlushFailures = 3;

    private void AppendDrafts(
        SourceState state,
        IReadOnlyList<ChangeDraft> drafts,
        CommitKind kind,
        SliceCause? cause,
        bool deferForOpenTransaction = true)
    {
        if (drafts.Count == 0) return;

        // enforce 档：行级主账由 CommitFactSliceTap 承担；钩子只保留 DDL（提交事实不覆盖结构变更）。
        if (_probeOnly)
        {
            drafts = drafts.Where(draft => draft.Op == ChangeOp.Ddl).ToList();
            if (drafts.Count == 0) return;
        }

        // 宿主事务在途：只记变更与 seq 区间，提交行统一在事务收尾时补写（CommitDraft.DeferCommit）。
        if (deferForOpenTransaction && state.TxOpen && state.TxCommitId is not null)
        {
            var deferred = new CommitDraft(
                state.TxCommitId, DateTimeOffset.UtcNow, cause?.Json, null, kind,
                DeferCommit: true, Coordinates: cause?.Coordinates);
            var deferredResult = state.Appender.AppendAsync(drafts, deferred).GetAwaiter().GetResult();
            if (!deferredResult.HasChanges) return;

            if (state.TxSeqLo == 0) state.TxSeqLo = deferredResult.SeqLo;
            state.TxSeqHi = deferredResult.SeqHi;
            if (kind != CommitKind.Normal) state.TxKind = kind;
            return;
        }

        // 非事务批：提交号取自持久化分配器；变更/头/提交行同批原子 ⇒ 失败不留半批，也不会把变更挂到旧提交号。
        var applied = false;
        state.Store.ExecuteAtomic(() =>
        {
            var commitId = AllocateCommitId(state);
            state.LastAttemptCommitId = commitId;
            var commit = new CommitDraft(
                commitId, DateTimeOffset.UtcNow, cause?.Json, null, kind,
                DeferCommit: false, Coordinates: cause?.Coordinates);
            var result = state.Appender.AppendAsync(drafts, commit).GetAwaiter().GetResult();
            if (!result.HasChanges) return;

            state.LastCommitId = commitId;
            state.CommitCount++;
            applied = true;
        });

        if (applied) TryAnchor(state);
    }

    /// <summary>
    /// 锚点写失败只可见化，不得升级为「整批失败」：原子批此时已提交，若走上抛路径，
    /// <see cref="Flush"/> 会回填 pending 并把同一内容再落一次账（重复 change 行 + head 反复推进）。
    /// </summary>
    private void TryAnchor(SourceState state)
    {
        try
        {
            MaybeAnchor(state);
        }
        catch (Exception ex)
        {
            SliceDiagnostics.Report("anchor-failed", ex, state.Key, state.LastCommitId);
        }
    }

    /// <summary>捕获失败统一处置（Enforce 抛出 / 否则诊断）。返回 false ⇒ 调用方须 `throw;`。</summary>
    private bool HandleCaptureFailure(SourceState? state, string? sourceKey, Exception ex, string code)
    {
        if (_mode == SliceMode.Enforce) return false;
        if (state is not null) ReportFailure(state, ex, code);
        else SliceDiagnostics.Report(code, ex, sourceKey);
        return true;
    }

    /// <summary>
    /// DDL 变化识别与草稿追加的唯一实现（摘要回滚由调用方按批失败语义处理）。
    /// 两处消费：<see cref="Flush"/>（force=false，与行变更同批）与事务收尾（force=true）。
    /// </summary>
    private bool TryAddDdlDraft(SourceState state, bool force, List<ChangeDraft> drafts)
    {
        var previousMasterDigest = state.MasterDigest;
        try
        {
            if (!DdlChanged(state, force)) return false;
        }
        catch
        {
            state.MasterDigest = previousMasterDigest;
            throw;
        }

        drafts.Add(new ChangeDraft(
            "*", "sqlite_master", ChangeOp.Ddl, state.MasterDigest, 0, DateTimeOffset.UtcNow));
        return true;
    }

    /// <summary>提交号 = 持久化序号 + 单一文法（禁进程内计数器当唯一来源）。</summary>
    private static string AllocateCommitId(SourceState state)
        => SliceCommitId.For(state.Key, state.Store.ReserveCommitOrdinal());

    private void FlushRefs(SourceState state)
    {
        List<(string Scope, string Name)> pending;
        lock (_refSync)
        {
            if (!_refQueues.TryGetValue(state.Key, out var queue) || queue.Count == 0) return;
            pending = queue.ToList();
            queue.Clear();
        }

        var seq = state.Store.GetMaxSeq();
        var commitId = state.TxCommitId ?? state.LastCommitId ?? "c-ref";
        var processed = 0;
        try
        {
            for (; processed < pending.Count; processed++)
            {
                var (scope, name) = pending[processed];
                try
                {
                    state.Store.AppendRef(new SliceRef(scope, name, seq, commitId));
                }
                catch (InvalidOperationException)
                {
                    // 同名已登记（ref 只增不改）⇒ 视为已达成，不因重放而失败。
                }
            }
        }
        catch
        {
            // 未处理项（含失败项）回填；已登记项不再重放。
            lock (_refSync)
            {
                var remaining = pending.Skip(processed).ToList();
                if (remaining.Count <= 0) return;
                if (!_refQueues.TryGetValue(state.Key, out var queue))
                    _refQueues[state.Key] = queue = new List<(string, string)>();
                queue.InsertRange(0, remaining);
            }

            throw;
        }
    }

    private void MaybeAnchor(SourceState state)
    {
        if (_anchorEveryN <= 0 || state.CommitCount == 0 || state.CommitCount % _anchorEveryN != 0) return;

        var buckets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using (var command = state.Connection.CreateCommand())
        {
            command.CommandText = "SELECT tbl,key,IFNULL(hash,'') FROM slice_head ORDER BY tbl,key;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var table = reader.GetString(0);
                if (!buckets.TryGetValue(table, out var lines)) buckets[table] = lines = new List<string>();
                lines.Add(reader.GetString(1) + "|" + reader.GetString(2));
            }
        }

        var seq = state.Store.GetMaxSeq();
        foreach (var bucket in buckets)
        {
            state.Store.AppendAnchor(new AnchorRecord(
                seq,
                bucket.Key,
                bucket.Value.Count,
                SliceIntegrity.Digest(bucket.Value)));
        }
    }

    private void ReportFailure(SourceState state, Exception ex, string code = "capture-error")
    {
        // 失败只做诊断（含源库/提交号身份）与计数；禁写「最大 seq+1」的伪 gap（后续成功变更会占用该 seq，
        // 二者互斥 ⇒ 账本永久不可判定）。真实数据丢弃由 Flush 的丢弃分支显式记账。
        SliceDiagnostics.Report(code, ex, state.Key, state.LastAttemptCommitId);
    }
}
