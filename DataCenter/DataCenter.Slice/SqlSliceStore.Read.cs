using Share.DataSlice;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace DataCenter.Slice;

/// <summary>SQL 载体的读面（同一写连接上使用；跨线程读请用 <see cref="SqlSliceReadStore"/>）。</summary>
internal sealed partial class SqlSliceStore
{
    public bool HasBlob(ContentId id)
    {
        using var command = _commands.CreateCommand("SELECT 1 FROM slice_blob WHERE hash=@h LIMIT 1;");
        command.Add("@h", id.Hash);
        return command.ExecuteScalar() is not null;
    }

    public byte[]? GetBlob(ContentId id)
    {
        using var command = _commands.CreateCommand("SELECT data FROM slice_blob WHERE hash=@h LIMIT 1;");
        command.Add("@h", id.Hash);
        return command.ExecuteScalar() as byte[];
    }

    public IReadOnlyList<ChangeRecord> GetChanges(long seqLoExclusive, long seqHiInclusive)
        => _commands.Query(
            "SELECT seq,commit_id,src,tbl,key,op,prev_hash,new_hash,bytes,at,cause_json FROM slice_change " +
            "WHERE seq > @lo AND seq <= @hi ORDER BY seq;",
            MapChange,
            new Dictionary<string, object> { ["@lo"] = seqLoExclusive, ["@hi"] = seqHiInclusive });

    public IReadOnlyList<ChangeRecord> GetHistory(string table, string key)
        => _commands.Query(
            "SELECT seq,commit_id,src,tbl,key,op,prev_hash,new_hash,bytes,at,cause_json FROM slice_change " +
            "WHERE tbl=@t AND key=@k ORDER BY seq;",
            MapChange,
            new Dictionary<string, object> { ["@t"] = table, ["@k"] = key });

    public SliceHeadRecord? GetHead(string table, string key)
        => _commands.Query(
            "SELECT seq,hash FROM slice_head WHERE tbl=@t AND key=@k LIMIT 1;",
            row => new SliceHeadRecord(row.Long(0), ToId(row.Text(1))),
            new Dictionary<string, object> { ["@t"] = table, ["@k"] = key }).FirstOrDefault();

    public IReadOnlyList<CommitRecord> GetCommits()
        => _commands.Query(
            "SELECT commit_id,seq_lo,seq_hi,at,cause_json,parent,kind FROM slice_commit ORDER BY seq_lo;",
            MapCommit);

    public CommitRecord? GetCommit(string commitId)
        => _commands.Query(
            "SELECT commit_id,seq_lo,seq_hi,at,cause_json,parent,kind FROM slice_commit WHERE commit_id=@c LIMIT 1;",
            MapCommit,
            new Dictionary<string, object> { ["@c"] = commitId }).FirstOrDefault();

    public IReadOnlyList<SliceRef> GetRefs()
        => _commands.Query(
            "SELECT scope,name,seq,commit_id FROM slice_ref ORDER BY scope,name;",
            row => new SliceRef(row.Text(0), row.Text(1), row.Long(2), row.Text(3)));

    public IReadOnlyList<GapRecord> GetGaps()
        => _commands.Query(
            "SELECT seq_lo,seq_hi,reason,at FROM slice_gap ORDER BY seq_lo;",
            row => new GapRecord(row.Long(0), row.Long(1), row.Text(2), row.DateTimeOffset(3)));

    public IReadOnlyList<AnchorRecord> GetAnchors()
        => _commands.Query(
            "SELECT seq,tbl,key_count,digest FROM slice_anchor ORDER BY seq,tbl;",
            row => new AnchorRecord(row.Long(0), row.Text(1), row.Int32(2), new ContentId(row.Text(3))));

    public long GetMaxSeq()
        => SqliteValue.Long(_commands.ExecuteScalar("SELECT IFNULL(MAX(seq),0) FROM slice_change;"));

    private static ChangeRecord MapChange(SqliteRow row)
        => new(
            row.Long(0),
            row.Text(1),
            row.Text(2),
            row.Text(3),
            row.Text(4),
            (ChangeOp)(int)row.Long(5),
            ToId(row.Text(6)),
            ToId(row.Text(7)),
            row.Long(8),
            row.DateTimeOffset(9),
            row.NullableText(10));

    private static CommitRecord MapCommit(SqliteRow row)
        => new(
            row.Text(0),
            row.Long(1),
            row.Long(2),
            row.DateTimeOffset(3),
            row.NullableText(4),
            row.NullableText(5),
            Enum.TryParse<CommitKind>(row.Text(6), out var kind) ? kind : CommitKind.Normal);
}
