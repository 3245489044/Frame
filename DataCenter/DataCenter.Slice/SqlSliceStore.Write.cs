using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>
/// SQL 载体（写侧）：绑定写连接、只在单写 worker 线程上使用（事务内落账 = SL3 原子提交的载体）。
/// 读侧由 <see cref="SqlSliceReadStore"/> 另开只读连接（不占写权）。
/// </summary>
internal sealed partial class SqlSliceStore : ISliceStore
{
    private readonly SQLiteConnection _connection;

    public SqlSliceStore(SQLiteConnection connection)
        => _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    private SQLiteCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    public void PutBlob(ContentId id, string codec, byte[] data)
    {
        using var command = Command("INSERT OR IGNORE INTO slice_blob(hash,codec,data) VALUES(@h,@c,@d);");
        command.Parameters.AddWithValue("@h", id.Hash);
        command.Parameters.AddWithValue("@c", codec);
        command.Parameters.AddWithValue("@d", data);
        command.ExecuteNonQuery();
    }

    public long AppendChange(
        string commitId,
        string sourceKey,
        string table,
        string key,
        ChangeOp op,
        ContentId? prev,
        ContentId? next,
        long bytes,
        DateTimeOffset at,
        string? causeJson)
    {
        using var command = Command(
            "INSERT INTO slice_change(commit_id,src,tbl,key,op,prev_hash,new_hash,bytes,at,cause_json) " +
            "VALUES(@c,@s,@t,@k,@o,@p,@n,@b,@a,@cause);");
        command.Parameters.AddWithValue("@c", commitId);
        command.Parameters.AddWithValue("@s", sourceKey);
        command.Parameters.AddWithValue("@t", table);
        command.Parameters.AddWithValue("@k", key);
        command.Parameters.AddWithValue("@o", (int)op);
        command.Parameters.AddWithValue("@p", Db(prev));
        command.Parameters.AddWithValue("@n", Db(next));
        command.Parameters.AddWithValue("@b", bytes);
        command.Parameters.AddWithValue("@a", at.ToString("O"));
        command.Parameters.AddWithValue("@cause", (object?)causeJson ?? DBNull.Value);
        command.ExecuteNonQuery();

        using var idCommand = Command("SELECT last_insert_rowid();");
        return Convert.ToInt64(idCommand.ExecuteScalar());
    }

    public void SetHead(string table, string key, ContentId? hash, long seq)
    {
        using var command = Command(
            "INSERT INTO slice_head(tbl,key,hash,seq) VALUES(@t,@k,@h,@s) " +
            "ON CONFLICT(tbl,key) DO UPDATE SET hash=excluded.hash, seq=excluded.seq;");
        command.Parameters.AddWithValue("@t", table);
        command.Parameters.AddWithValue("@k", key);
        command.Parameters.AddWithValue("@h", Db(hash));
        command.Parameters.AddWithValue("@s", seq);
        command.ExecuteNonQuery();
    }

    public void AppendCommit(CommitRecord commit)
    {
        using var command = Command(
            "INSERT INTO slice_commit(commit_id,seq_lo,seq_hi,at,cause_json,parent,kind) VALUES(@c,@lo,@hi,@a,@cause,@p,@k);");
        command.Parameters.AddWithValue("@c", commit.CommitId);
        command.Parameters.AddWithValue("@lo", commit.SeqLo);
        command.Parameters.AddWithValue("@hi", commit.SeqHi);
        command.Parameters.AddWithValue("@a", commit.At.ToString("O"));
        command.Parameters.AddWithValue("@cause", (object?)commit.CauseJson ?? DBNull.Value);
        command.Parameters.AddWithValue("@p", (object?)commit.Parent ?? DBNull.Value);
        command.Parameters.AddWithValue("@k", commit.Kind.ToString());
        command.ExecuteNonQuery();
    }

    public void AppendRef(SliceRef reference)
    {
        using (var exists = Command("SELECT 1 FROM slice_ref WHERE scope=@s AND name=@n LIMIT 1;"))
        {
            exists.Parameters.AddWithValue("@s", reference.Scope);
            exists.Parameters.AddWithValue("@n", reference.Name);
            if (exists.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException(
                    $"切片引用重复登记：scope='{reference.Scope}' name='{reference.Name}'（ref 只增不改）。");
            }
        }

        using var command = Command("INSERT INTO slice_ref(scope,name,seq,commit_id) VALUES(@s,@n,@q,@c);");
        command.Parameters.AddWithValue("@s", reference.Scope);
        command.Parameters.AddWithValue("@n", reference.Name);
        command.Parameters.AddWithValue("@q", reference.Seq);
        command.Parameters.AddWithValue("@c", reference.CommitId);
        command.ExecuteNonQuery();
    }

    public void AppendGap(GapRecord gap)
    {
        using var command = Command("INSERT INTO slice_gap(seq_lo,seq_hi,reason,at) VALUES(@lo,@hi,@r,@a);");
        command.Parameters.AddWithValue("@lo", gap.SeqLo);
        command.Parameters.AddWithValue("@hi", gap.SeqHi);
        command.Parameters.AddWithValue("@r", gap.Reason);
        command.Parameters.AddWithValue("@a", gap.At.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void AppendAnchor(AnchorRecord anchor)
    {
        using var command = Command("INSERT INTO slice_anchor(seq,tbl,key_count,digest) VALUES(@s,@t,@k,@d);");
        command.Parameters.AddWithValue("@s", anchor.Seq);
        command.Parameters.AddWithValue("@t", anchor.Table);
        command.Parameters.AddWithValue("@k", anchor.KeyCount);
        command.Parameters.AddWithValue("@d", anchor.Digest.Hash);
        command.ExecuteNonQuery();
    }

    private static object Db(ContentId? id) => id is { } value ? value.Hash : DBNull.Value;

    private static long ToLong(object? value) => value is null or DBNull ? 0L : Convert.ToInt64(value);

    private static string ToText(object? value) => value is null or DBNull ? string.Empty : Convert.ToString(value) ?? string.Empty;

    private static ContentId? ToId(object? value)
        => value is null or DBNull || string.IsNullOrEmpty(Convert.ToString(value)) ? null : new ContentId(Convert.ToString(value)!);
}
