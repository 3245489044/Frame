using System.Data.SQLite;
using System.Diagnostics;
using System.Text;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（flush 段）：入队 → 回读 → 内容寻址 → 事务内落账。</summary>
public sealed partial class SliceCaptureObserver
{
    /// <summary>
    /// 未进主账的表 ⇒ 覆盖缺口显式登记（<c>slice_coverage_gap</c>）：未声明表与 <c>capture=probe</c> 表
    /// 的变更不进主账，但缺口必须可审计，否则读面会把「没有记录」当成「没有变更」（SL5）。
    /// <para><c>capture=off</c> 的表已在回调处显式排除，不会走到本方法（不记缺口）。</para>
    /// <para>不再是「下一 seq 位」的伪区间：覆盖缺口不占 seq、不制造序列洞；同 (源,表,执行) 只保留一行，
    /// 重复观测递增 occurrence_count 并推进 last_seen_at（X-05/N-01）。</para>
    /// </summary>
    private void RecordCoverageGaps(SourceState state, IEnumerable<KeyValuePair<string, string>> gaps)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var gap in gaps)
        {
            try
            {
                state.Store.UpsertCoverageGap(new CoverageGapRecord(
                    state.Key, gap.Key, now, now, state.LastAttemptCommitId, null, gap.Value, 1));
            }
            catch (Exception ex)
            {
                SliceDiagnostics.Report("coverage-gap-failed", ex, state.Key, detail: gap.Key);
            }
        }
    }

    private void Flush(SourceState state)
    {
        List<PendingRow> pending;
        List<KeyValuePair<string, string>> unregistered;
        lock (state.Sync)
        {
            unregistered = state.UnregisteredPending.Count == 0
                ? new List<KeyValuePair<string, string>>()
                : state.UnregisteredPending.ToList();
            state.UnregisteredPending.Clear();
            pending = state.Pending.Count == 0 ? new List<PendingRow>() : state.Pending.ToList();
            if (state.Pending.Count > 0) state.Pending.Clear();
        }

        // 覆盖缺口先登记：未登记表的写入不进主账，但缺口必须可审计（SL5：禁以「没有记录」暗示「没有变更」）。
        if (unregistered.Count > 0)
        {
            RecordCoverageGaps(state, unregistered);
        }

        if (pending.Count == 0) return;

        var previousMasterDigest = state.MasterDigest;
        var cause = _cause.CurrentCause();
        try
        {
            // 主账由提交出口承担时：钩子只做行形状探针，不读行、不写 slice_rowkey。
            var drafts = _rowLedgerByTap ? ProbeShapes(state, pending) : BuildDrafts(state, pending);
            TryAddDdlDraft(state, force: false, drafts);

            if (drafts.Count > 0)
            {
                AppendDrafts(state, drafts, ResolveCommitKind(drafts), cause);
            }

            state.FlushFailures = 0;
        }
        catch (Exception ex)
        {
            // 原子批失败 ⇒ 本批未落账，可安全重放；达上限才放弃并显式可见化（禁一次失败即静默丢弃）。
            state.MasterDigest = previousMasterDigest;
            state.FlushFailures++;
            if (state.FlushFailures < MaxConsecutiveFlushFailures)
            {
                lock (state.Sync) { state.Pending.InsertRange(0, pending); }
            }
            else
            {
                SliceDiagnostics.Report("capture-drop", ex, state.Key, state.LastAttemptCommitId);
                state.FlushFailures = 0;
            }

            throw;
        }

        // 引用补写与变更批次解耦：失败不重放已落账的变更草稿，只报告。
        if (!state.TxOpen)
        {
            try
            {
                FlushRefs(state);
            }
            catch (Exception ex)
            {
                SliceDiagnostics.Report("ref-flush-failed", ex, state.Key, state.LastAttemptCommitId);
            }
        }
    }

    private static CommitKind ResolveCommitKind(IReadOnlyList<ChangeDraft> drafts)
    {
        foreach (var draft in drafts)
        {
            if (draft.Op == ChangeOp.Ddl) return CommitKind.Ddl;
        }

        return drafts.Count == 1 && drafts[0].Op == ChangeOp.Bulk ? CommitKind.Bulk : CommitKind.Normal;
    }

    private List<ChangeDraft> BuildDrafts(SourceState state, List<PendingRow> pending)
    {
        var drafts = new List<ChangeDraft>();

        if (pending.Count > _bulkRowThreshold)
        {
            foreach (var group in pending.GroupBy(p => p.Table))
            {
                drafts.Add(new ChangeDraft(
                    group.Key,
                    "*",
                    ChangeOp.Bulk,
                    "rows=" + group.Count().ToString(),
                    0,
                    DateTimeOffset.UtcNow));
            }

            return drafts;
        }

        foreach (var (table, rowId, driverOp) in pending)
        {
            if (!SliceSchema.IsSafeIdentifier(table))
            {
                SliceDiagnostics.Report("unsafe-table", null, state.Key);
                continue;
            }

            var shape = ResolveShape(state, table);
            if (shape is null)
            {
                // 无行形状不得静默丢弃：落可见缺口（与 capture-probe/未登记写同表登记）。
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    state.Store.UpsertCoverageGap(new CoverageGapRecord(
                        state.Key, table, now, now, state.LastAttemptCommitId, null,
                        "capture-full-without-content-column", 1));
                }
                catch (Exception ex)
                {
                    SliceDiagnostics.Report("coverage-gap-failed", ex, state.Key, detail: table);
                }

                continue;
            }

            var (key, doc) = TryReadRow(state.Connection, table, shape, rowId);
            if (key is null)
            {
                // 删除：驱动不提供旧值；键取自本会话缓存 / slice_rowkey / 行号占位（可见、不伪装）。
                var delKey = state.RowKeys.TryGetValue((table, rowId), out var cached)
                    ? cached
                    : state.Store.FindRowKey(table, rowId) ?? "#rid:" + rowId;
                drafts.Add(new ChangeDraft(table, delKey, ChangeOp.Delete, null, 0, DateTimeOffset.UtcNow));
                state.RowKeys.Remove((table, rowId));
                continue;
            }

            state.RowKeys[(table, rowId)] = key;
            state.Store.UpsertRowKey(table, rowId, key, state.Store.GetMaxSeq());
            var head = state.Store.GetHead(table, key);
            // 操作类型 = 驱动事实（X-07）；仅「首次落账」归一为 Insert（无前值可回溯），
            // 批内后续语句按驱动的 Insert/Update 落账，禁由最终行状态反推全部历史操作。
            var op = driverOp == ChangeOp.Update && head?.Hash is null ? ChangeOp.Insert : driverOp;
            drafts.Add(new ChangeDraft(
                table,
                key,
                op,
                doc,
                Encoding.UTF8.GetByteCount(doc ?? string.Empty),
                DateTimeOffset.UtcNow));
        }

        return drafts;
    }

    /// <summary>
    /// probe 档行探针（E1）：只校验表形状并保留 <c>unknown-table</c> 可见性，
    /// 不读行内容、不写 <see cref="SourceState.RowKeys"/>、不写 <c>slice_rowkey</c>。
    /// </summary>
    private List<ChangeDraft> ProbeShapes(SourceState state, List<PendingRow> pending)
    {
        foreach (var table in pending.Select(row => row.Table).Distinct(StringComparer.Ordinal))
        {
            _ = ResolveShape(state, table);
        }

        return new List<ChangeDraft>();
    }

    /// <summary>行形状解析：未注入委托 ⇒ 旧节点形（过渡）；注入但未命中 ⇒ 每表一次诊断（禁刷屏）。</summary>
    private SliceRowShape? ResolveShape(SourceState state, string table)
    {
        if (_rowShape is null) return LegacyShape;
        var shape = _rowShape(table);
        if (shape is not null) return shape;
        if (state.UnknownTables.Add(table))
        {
            SliceDiagnostics.Report("unknown-table", null, state.Key, detail: table);
        }

        return null;
    }

    /// <summary>过渡默认形状（未注入声明时）；SQL 侧不再写死列名。</summary>
    private static readonly SliceRowShape LegacyShape = new("NodeKey", "Doc");

    private static (string? Key, string? Doc) TryReadRow(
        SQLiteConnection connection, string table, SliceRowShape shape, long rowId)
    {
        if (!SliceSchema.IsSafeIdentifier(shape.KeyColumn) || !SliceSchema.IsSafeIdentifier(shape.ContentColumn))
        {
            SliceDiagnostics.Report("unsafe-row-shape", null, table);
            return (null, null);
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT [" + shape.KeyColumn + "],[" + shape.ContentColumn + "] FROM [" + table + "] " +
            "WHERE rowid=@id LIMIT 1;";
        command.Parameters.AddWithValue("@id", rowId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return (null, null);
        var key = reader.IsDBNull(0) ? null : reader.GetString(0);
        var doc = reader.IsDBNull(1) ? null : reader.GetString(1);
        return (key, doc);
    }

    private static bool ProbeHook()
    {
        try
        {
            using var connection = new SQLiteConnection("Data Source=:memory:");
            connection.Open();
            var hits = 0;
            SubscribeUpdate(connection, (_, _) => hits++);
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE probe(x INTEGER); INSERT INTO probe(x) VALUES(1);";
            command.ExecuteNonQuery();
            return hits >= 1;
        }
        catch (Exception ex)
        {
            SliceDiagnostics.Report("probe-failed", ex);
            return false;
        }
    }

    private static string ComputeMasterDigest(SQLiteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type,name,IFNULL(sql,'') FROM sqlite_master ORDER BY type,name;";
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
        {
            lines.Add(reader.GetString(0) + "|" + reader.GetString(1) + "|" + reader.GetString(2));
        }

        return SliceIntegrity.Digest(lines).Hash;
    }

    private bool DdlChanged(SourceState state, bool force)
    {
        var now = Stopwatch.GetTimestamp();
        if (!force && now - state.LastMasterScanTicks < Stopwatch.Frequency / 4) return false;
        state.LastMasterScanTicks = now;

        var digest = ComputeMasterDigest(state.Connection);
        if (string.Equals(digest, state.MasterDigest, StringComparison.Ordinal)) return false;
        state.MasterDigest = digest;
        return true;
    }
}
