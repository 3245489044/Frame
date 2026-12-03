using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（落账/锚点/失败可见化段）。</summary>
public sealed partial class SliceCaptureObserver
{
    private void AppendDrafts(SourceState state, IReadOnlyList<ChangeDraft> drafts, CommitKind kind)
    {
        if (drafts.Count == 0) return;

        var commitId = state.TxOpen && state.TxCommitId is not null ? state.TxCommitId : NextCommitId(state);
        var commit = new CommitDraft(commitId, DateTimeOffset.UtcNow, _cause.CurrentCauseJson(), null, kind, state.TxOpen);
        var result = state.Appender.AppendAsync(drafts, commit).GetAwaiter().GetResult();
        if (!result.HasChanges) return;

        if (state.TxOpen)
        {
            if (state.TxSeqLo == 0) state.TxSeqLo = result.SeqLo;
            state.TxSeqHi = result.SeqHi;
            if (kind != CommitKind.Normal) state.TxKind = kind;
        }
        else
        {
            state.LastCommitId = commitId;
            state.CommitCount++;
            MaybeAnchor(state);
        }
    }

    private void FlushRefs(SourceState state)
    {
        List<(string Scope, string Name)> pending;
        lock (_refSync)
        {
            if (_refQueue.Count == 0) return;
            pending = _refQueue.ToList();
            _refQueue.Clear();
        }

        var seq = state.Store.GetMaxSeq();
        var commitId = state.TxCommitId ?? state.LastCommitId ?? "c-ref";
        foreach (var (scope, name) in pending)
        {
            state.Store.AppendRef(new SliceRef(scope, name, seq, commitId));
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

    private static string NextCommitId(SourceState state)
    {
        state.TxCounter++;
        var dbKey = Path.GetFileNameWithoutExtension(state.Key);
        return $"c-{dbKey}-{state.TxCounter}";
    }

    private void ReportFailure(SourceState state, Exception ex)
    {
        SliceDiagnostics.Report("capture-error", ex);
        try
        {
            var seq = state.Store.GetMaxSeq();
            state.Store.AppendGap(new GapRecord(seq + 1, seq + 1, "capture_error", DateTimeOffset.UtcNow));
        }
        catch (Exception gapError)
        {
            SliceDiagnostics.Report("gap-failed", gapError);
        }
    }
}
