using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>SQL 载体的读面（同一写连接上使用；跨线程读请用 <see cref="SqlSliceReadStore"/>）。</summary>
internal sealed partial class SqlSliceStore
{
    public bool HasBlob(ContentId id)
    {
        using var command = Command("SELECT 1 FROM slice_blob WHERE hash=@h LIMIT 1;");
        command.Parameters.AddWithValue("@h", id.Hash);
        return command.ExecuteScalar() is not null;
    }

    public byte[]? GetBlob(ContentId id)
    {
        using var command = Command("SELECT data FROM slice_blob WHERE hash=@h LIMIT 1;");
        command.Parameters.AddWithValue("@h", id.Hash);
        return command.ExecuteScalar() as byte[];
    }

    public IReadOnlyList<ChangeRecord> GetChanges(long seqLoExclusive, long seqHiInclusive)
    {
        using var command = Command(
            "SELECT seq,commit_id,src,tbl,key,op,prev_hash,new_hash,bytes,at,cause_json FROM slice_change " +
            "WHERE seq > @lo AND seq <= @hi ORDER BY seq;");
        command.Parameters.AddWithValue("@lo", seqLoExclusive);
        command.Parameters.AddWithValue("@hi", seqHiInclusive);
        return ReadChanges(command);
    }

    public IReadOnlyList<ChangeRecord> GetHistory(string table, string key)
    {
        using var command = Command(
            "SELECT seq,commit_id,src,tbl,key,op,prev_hash,new_hash,bytes,at,cause_json FROM slice_change " +
            "WHERE tbl=@t AND key=@k ORDER BY seq;");
        command.Parameters.AddWithValue("@t", table);
        command.Parameters.AddWithValue("@k", key);
        return ReadChanges(command);
    }

    public SliceHeadRecord? GetHead(string table, string key)
    {
        using var command = Command("SELECT seq,hash FROM slice_head WHERE tbl=@t AND key=@k LIMIT 1;");
        command.Parameters.AddWithValue("@t", table);
        command.Parameters.AddWithValue("@k", key);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new SliceHeadRecord(ToLong(reader.GetValue(0)), ToId(reader.GetValue(1))) : null;
    }

    public IReadOnlyList<CommitRecord> GetCommits()
    {
        using var command = Command("SELECT commit_id,seq_lo,seq_hi,at,cause_json,parent,kind FROM slice_commit ORDER BY seq_lo;");
        using var reader = command.ExecuteReader();
        var result = new List<CommitRecord>();
        while (reader.Read())
        {
            result.Add(new CommitRecord(
                ToText(reader.GetValue(0)),
                ToLong(reader.GetValue(1)),
                ToLong(reader.GetValue(2)),
                DateTimeOffset.Parse(ToText(reader.GetValue(3))),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                Enum.TryParse<CommitKind>(ToText(reader.GetValue(6)), out var kind) ? kind : CommitKind.Normal));
        }

        return result;
    }
    public CommitRecord? GetCommit(string commitId)
    {
        using var command = Command(
            "SELECT commit_id,seq_lo,seq_hi,at,cause_json,parent,kind FROM slice_commit WHERE commit_id=@c LIMIT 1;");
        command.Parameters.AddWithValue("@c", commitId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new CommitRecord(
            ToText(reader.GetValue(0)),
            ToLong(reader.GetValue(1)),
            ToLong(reader.GetValue(2)),
            DateTimeOffset.Parse(ToText(reader.GetValue(3))),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            Enum.TryParse<CommitKind>(ToText(reader.GetValue(6)), out var kind) ? kind : CommitKind.Normal);
    }

    public IReadOnlyList<SliceRef> GetRefs()
    {
        using var command = Command("SELECT scope,name,seq,commit_id FROM slice_ref ORDER BY scope,name;");
        using var reader = command.ExecuteReader();
        var result = new List<SliceRef>();
        while (reader.Read())
        {
            result.Add(new SliceRef(
                ToText(reader.GetValue(0)),
                ToText(reader.GetValue(1)),
                ToLong(reader.GetValue(2)),
                ToText(reader.GetValue(3))));
        }

        return result;
    }

    public IReadOnlyList<GapRecord> GetGaps()
    {
        using var command = Command("SELECT seq_lo,seq_hi,reason,at FROM slice_gap ORDER BY seq_lo;");
        using var reader = command.ExecuteReader();
        var result = new List<GapRecord>();
        while (reader.Read())
        {
            result.Add(new GapRecord(
                ToLong(reader.GetValue(0)),
                ToLong(reader.GetValue(1)),
                ToText(reader.GetValue(2)),
                DateTimeOffset.Parse(ToText(reader.GetValue(3)))));
        }

        return result;
    }

    public IReadOnlyList<AnchorRecord> GetAnchors()
    {
        using var command = Command("SELECT seq,tbl,key_count,digest FROM slice_anchor ORDER BY seq,tbl;");
        using var reader = command.ExecuteReader();
        var result = new List<AnchorRecord>();
        while (reader.Read())
        {
            result.Add(new AnchorRecord(
                ToLong(reader.GetValue(0)),
                ToText(reader.GetValue(1)),
                (int)ToLong(reader.GetValue(2)),
                new ContentId(ToText(reader.GetValue(3)))));
        }

        return result;
    }

    public long GetMaxSeq()
    {
        using var command = Command("SELECT IFNULL(MAX(seq),0) FROM slice_change;");
        return ToLong(command.ExecuteScalar());
    }

    private static IReadOnlyList<ChangeRecord> ReadChanges(SQLiteCommand command)
    {
        using var reader = command.ExecuteReader();
        var result = new List<ChangeRecord>();
        while (reader.Read())
        {
            result.Add(new ChangeRecord(
                ToLong(reader.GetValue(0)),
                ToText(reader.GetValue(1)),
                ToText(reader.GetValue(2)),
                ToText(reader.GetValue(3)),
                ToText(reader.GetValue(4)),
                (ChangeOp)(int)ToLong(reader.GetValue(5)),
                ToId(reader.GetValue(6)),
                ToId(reader.GetValue(7)),
                ToLong(reader.GetValue(8)),
                DateTimeOffset.Parse(ToText(reader.GetValue(9))),
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return result;
    }
}
