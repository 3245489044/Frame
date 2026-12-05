using System.Data.SQLite;
using Share.DataSlice;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace DataCenter.Slice;

/// <summary>
/// SQL 载体（写侧）：绑定写连接、只在单写 worker 线程上使用（事务内落账 = SL3 原子提交的载体）。
/// 读侧由 <see cref="SqlSliceReadStore"/> 另开只读连接（不占写权）。
/// </summary>
internal sealed partial class SqlSliceStore : ISliceStore
{
    private readonly SQLiteConnection _connection;
    private readonly SqliteConnectionSession _commands;
    private readonly SqliteAtomicBatch _atomic;
    private bool _schemaReady;

    public SqlSliceStore(SQLiteConnection connection)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _commands = new SqliteConnectionSession(connection);
        _atomic = new SqliteAtomicBatch(connection);
    }

    /// <summary>建表幂等（懒加载一次）：直接使用本载体（未走写 host 的 OnOpened）时也自足。</summary>
    private void EnsureSchema()
    {
        if (_schemaReady) return;
        SliceSchema.Ensure(_connection);
        _schemaReady = true;
    }

    public void PutBlob(ContentId id, string codec, byte[] data)
    {
        using var command = _commands.CreateCommand("INSERT OR IGNORE INTO slice_blob(hash,codec,data) VALUES(@h,@c,@d);");
        command.Add("@h", id.Hash).Add("@c", codec).Add("@d", data);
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
        string? causeJson,
        SliceCoordinates? coordinates = null)
    {
        using var command = _commands.CreateCommand(
            "INSERT INTO slice_change(commit_id,src,tbl,key,op,prev_hash,new_hash,bytes,at,cause_json," +
            "scope_id,segment_id,ordinal,actor_id) " +
            "VALUES(@c,@s,@t,@k,@o,@p,@n,@b,@a,@cause,@scope,@segment,@ordinal,@actor);");
        command.Add("@c", commitId);
        command.Add("@s", sourceKey);
        command.Add("@t", table);
        command.Add("@k", key);
        command.Add("@o", (int)op);
        command.Add("@p", prev?.Hash);
        command.Add("@n", next?.Hash);
        command.Add("@b", bytes);
        command.Add("@a", at.ToString("O"));
        command.Add("@cause", causeJson);
        command.Add("@scope", coordinates?.ScopeId);
        command.Add("@segment", coordinates?.SegmentId);
        command.Add("@ordinal", coordinates?.Ordinal);
        command.Add("@actor", coordinates?.ActorId);
        command.ExecuteNonQuery();

        using var idCommand = _commands.CreateCommand("SELECT last_insert_rowid();");
        return SqliteValue.Long(idCommand.ExecuteScalar());
    }

    public void SetHead(string table, string key, ContentId? hash, long seq)
    {
        using var command = _commands.CreateCommand(
            "INSERT INTO slice_head(tbl,key,hash,seq) VALUES(@t,@k,@h,@s) " +
            "ON CONFLICT(tbl,key) DO UPDATE SET hash=excluded.hash, seq=excluded.seq;");
        command.Add("@t", table);
        command.Add("@k", key);
        command.Add("@h", hash?.Hash);
        command.Add("@s", seq);
        command.ExecuteNonQuery();
    }

    public void AppendCommit(CommitRecord commit)
    {
        using var command = _commands.CreateCommand(
            "INSERT INTO slice_commit(commit_id,seq_lo,seq_hi,at,cause_json,parent,kind) VALUES(@c,@lo,@hi,@a,@cause,@p,@k);");
        command.Add("@c", commit.CommitId);
        command.Add("@lo", commit.SeqLo);
        command.Add("@hi", commit.SeqHi);
        command.Add("@a", commit.At.ToString("O"));
        command.Add("@cause", commit.CauseJson);
        command.Add("@p", commit.Parent);
        command.Add("@k", commit.Kind.ToString());
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// 提交序号分配（持久化单源）：<c>slice_meta.commit_seq</c> 自增，进程重启续号。
    /// 装载期与首写同一连接（单写 worker 串行），无需额外锁。
    /// </summary>
    public long ReserveCommitOrdinal()
    {
        EnsureSchema();
        using (var init = _commands.CreateCommand("INSERT OR IGNORE INTO slice_meta(name,value) VALUES('commit_seq',0);"))
        {
            init.ExecuteNonQuery();
        }

        using (var bump = _commands.CreateCommand("UPDATE slice_meta SET value=value+1 WHERE name='commit_seq';"))
        {
            bump.ExecuteNonQuery();
        }

        using var read = _commands.CreateCommand("SELECT value FROM slice_meta WHERE name='commit_seq';");
        return SqliteValue.Long(read.ExecuteScalar());
    }

    /// <summary>回滚后补齐已在本事务分配、但随回滚撤销的提交序号；只推进分配器，不写 change/commit/head。</summary>
    public void EnsureCommitOrdinalAtLeast(long ordinal)
    {
        if (ordinal <= 0) return;
        EnsureSchema();
        using var command = _commands.CreateCommand(
            "INSERT INTO slice_meta(name,value) VALUES('commit_seq',@v) " +
            "ON CONFLICT(name) DO UPDATE SET value=MAX(value,@v);");
        command.Add("@v", ordinal);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// 原子写批：变更行/头/提交行同批可见，失败整体回滚（不再出现「变更已落账、提交行失败」的半批状态）。
    /// 已在事务内（宿主事务/嵌套）⇒ 内联，由外层事务负责提交或回滚。
    /// </summary>
    public void ExecuteAtomic(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        EnsureSchema();
        _atomic.Execute(action);
    }

    public void AppendRef(SliceRef reference)
    {
        using (var exists = _commands.CreateCommand("SELECT 1 FROM slice_ref WHERE scope=@s AND name=@n LIMIT 1;"))
        {
            exists.Add("@s", reference.Scope).Add("@n", reference.Name);
            if (exists.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException(
                    $"切片引用重复登记：scope='{reference.Scope}' name='{reference.Name}'（ref 只增不改）。");
            }
        }

        using var command = _commands.CreateCommand("INSERT INTO slice_ref(scope,name,seq,commit_id) VALUES(@s,@n,@q,@c);");
        command.Add("@s", reference.Scope);
        command.Add("@n", reference.Name);
        command.Add("@q", reference.Seq);
        command.Add("@c", reference.CommitId);
        command.ExecuteNonQuery();
    }

    public void AppendGap(GapRecord gap)
    {
        using var command = _commands.CreateCommand("INSERT INTO slice_gap(seq_lo,seq_hi,reason,at) VALUES(@lo,@hi,@r,@a);");
        command.Add("@lo", gap.SeqLo);
        command.Add("@hi", gap.SeqHi);
        command.Add("@r", gap.Reason);
        command.Add("@a", gap.At.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void AppendAnchor(AnchorRecord anchor)
    {
        using var command = _commands.CreateCommand("INSERT INTO slice_anchor(seq,tbl,key_count,digest) VALUES(@s,@t,@k,@d);");
        command.Add("@s", anchor.Seq);
        command.Add("@t", anchor.Table);
        command.Add("@k", anchor.KeyCount);
        command.Add("@d", anchor.Digest.Hash);
        command.ExecuteNonQuery();
    }

    /// <summary>行号 → 键（删除时驱动不提供旧值，用派生索引恢复；单写者 = 捕获观察者）。</summary>
    public void UpsertRowKey(string table, long rowId, string key, long seq)
    {
        using var command = _commands.CreateCommand(
            "INSERT INTO slice_rowkey(tbl,rowid,key,seq) VALUES(@t,@r,@k,@s) " +
            "ON CONFLICT(tbl,rowid) DO UPDATE SET key=excluded.key, seq=excluded.seq;");
        command.Add("@t", table);
        command.Add("@r", rowId);
        command.Add("@k", key);
        command.Add("@s", seq);
        command.ExecuteNonQuery();
    }

    public string? FindRowKey(string table, long rowId)
    {
        using var command = _commands.CreateCommand("SELECT key FROM slice_rowkey WHERE tbl=@t AND rowid=@r LIMIT 1;");
        command.Add("@t", table);
        command.Add("@r", rowId);
        return command.ExecuteScalar() as string;
    }

    public void RemoveRowKey(string table, long rowId)
    {
        using var command = _commands.CreateCommand("DELETE FROM slice_rowkey WHERE tbl=@t AND rowid=@r;");
        command.Add("@t", table);
        command.Add("@r", rowId);
        command.ExecuteNonQuery();
    }

    private static ContentId? ToId(string? value)
        => string.IsNullOrEmpty(value) ? null : new ContentId(value);
}
