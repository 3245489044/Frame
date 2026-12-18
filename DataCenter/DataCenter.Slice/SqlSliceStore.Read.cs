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
        var rows = _commands.Query(
            "SELECT codec, data FROM slice_blob WHERE hash=@h LIMIT 1;",
            row => new BlobRow(row.NullableText(0), row.Bytes(1)),
            new Dictionary<string, object> { ["@h"] = id.Hash });
        if (rows.Count == 0 || rows[0].Data is null) return null;
        return SliceBlobCodec.Decode(rows[0].Codec, rows[0].Data);
    }

    private readonly record struct BlobRow(string? Codec, byte[]? Data);

    private static readonly string ChangeSelectColumns = string.Join(",", SliceSchema.ChangeColumns);

    public IReadOnlyList<ChangeRecord> GetChanges(long seqLoExclusive, long seqHiInclusive)
        => _commands.Query(
            "SELECT " + ChangeSelectColumns + " FROM slice_change " +
            "WHERE seq > @lo AND seq <= @hi ORDER BY seq;",
            MapChange,
            new Dictionary<string, object> { ["@lo"] = seqLoExclusive, ["@hi"] = seqHiInclusive });

    /// <summary>按通用坐标取区间变更（走 ix_slice_change_span / seg；未使用的过滤参数传 null）。</summary>
    public IReadOnlyList<ChangeRecord> GetChangesBySpan(
        string? scopeId, string? segmentId, int? ordinal, long seqLoExclusive, long seqHiInclusive)
    {
        var sql = "SELECT " + ChangeSelectColumns + " FROM slice_change " +
                  "WHERE seq > @lo AND seq <= @hi";
        var parameters = new Dictionary<string, object>
        {
            ["@lo"] = seqLoExclusive,
            ["@hi"] = seqHiInclusive,
        };
        if (scopeId is not null)
        {
            sql += " AND scope_id = @scope";
            parameters["@scope"] = scopeId;
        }

        if (segmentId is not null)
        {
            sql += " AND segment_id = @segment";
            parameters["@segment"] = segmentId;
        }

        if (ordinal is not null)
        {
            sql += " AND ordinal = @ordinal";
            parameters["@ordinal"] = ordinal.Value;
        }

        sql += " ORDER BY seq;";
        return _commands.Query(sql, MapChange, parameters);
    }

    public IReadOnlyList<ChangeRecord> GetHistory(string table, string key)
        => _commands.Query(
            "SELECT " + ChangeSelectColumns + " FROM slice_change " +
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
            row.NullableText(10),
            ToCoordinates(row.NullableText(11), row.NullableText(12),
                row.IsNull(13) ? null : row.Int32(13), row.NullableText(14)));

    private static SliceCoordinates? ToCoordinates(string? scope, string? segment, int? ordinal, string? actor)
    {
        if (scope is null && segment is null && ordinal is null && actor is null) return null;
        return new SliceCoordinates(scope, segment, ordinal, actor);
    }

    /// <summary>旧宿主无结果通知时，用事务内账本行是否熬过收尾判断提交；查询异常由调用方按未知处理。</summary>
    public long CountChangesForCommit(string commitId)
        => _commands.Query(
            "SELECT COUNT(1) FROM slice_change WHERE commit_id=@c;",
            row => row.Long(0),
            new Dictionary<string, object> { ["@c"] = commitId }).FirstOrDefault();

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
