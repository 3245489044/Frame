using System.Data.SQLite;
using System.Diagnostics;
using System.Text;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（flush 段）：入队 → 回读 → 内容寻址 → 事务内落账。</summary>
public sealed partial class SliceCaptureObserver
{
    private void Flush(SourceState state)
    {
        List<(string Table, long RowId)> pending;
        lock (state.Sync)
        {
            if (state.Pending.Count == 0) return;
            pending = state.Pending.ToList();
            state.Pending.Clear();
        }

        var drafts = BuildDrafts(state, pending);
        if (drafts.Count > 0)
        {
            var kind = drafts.Count == 1 && drafts[0].Op == ChangeOp.Bulk ? CommitKind.Bulk : CommitKind.Normal;
            AppendDrafts(state, drafts, kind);
        }

        if (DdlChanged(state, force: false))
        {
            AppendDrafts(state, new[]
            {
                new ChangeDraft("*", "sqlite_master", ChangeOp.Ddl, state.MasterDigest, 0, DateTimeOffset.UtcNow),
            }, CommitKind.Ddl);
        }

        if (!state.TxOpen) FlushRefs(state);
    }

    private List<ChangeDraft> BuildDrafts(SourceState state, List<(string Table, long RowId)> pending)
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

        foreach (var (table, rowId) in pending)
        {
            if (!SliceSchema.IsSafeIdentifier(table))
            {
                SliceDiagnostics.Report("unsafe-table", null);
                continue;
            }

            var (key, doc) = TryReadRow(state.Connection, table, rowId);
            if (key is null)
            {
                // 删除：驱动不提供旧值，键取自本次会话已见缓存；不可知则用行号占位（可见、不伪装）。
                var delKey = state.RowKeys.TryGetValue((table, rowId), out var cached) ? cached : "#rid:" + rowId;
                drafts.Add(new ChangeDraft(table, delKey, ChangeOp.Delete, null, 0, DateTimeOffset.UtcNow));
                state.RowKeys.Remove((table, rowId));
                continue;
            }

            state.RowKeys[(table, rowId)] = key;
            var head = state.Store.GetHead(table, key);
            var op = head?.Hash is null ? ChangeOp.Insert : ChangeOp.Update;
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

    private static (string? Key, string? Doc) TryReadRow(SQLiteConnection connection, string table, long rowId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT [NodeKey],[Doc] FROM [" + table + "] WHERE [Id]=@id LIMIT 1;";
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
