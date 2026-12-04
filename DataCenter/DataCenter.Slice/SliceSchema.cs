using System.Data.SQLite;

namespace DataCenter.Slice;

/// <summary>
/// 切面落表结构（每个 in-scope 源库内建，与业务写同事务）。唯一 DDL 单源：门禁自检与运行期共用本类，禁脚本另写一套。
/// </summary>
public static class SliceSchema
{
    public const string ChangeTable = "slice_change";
    public const string BlobTable = "slice_blob";
    public const string HeadTable = "slice_head";
    public const string CommitTable = "slice_commit";
    public const string RefTable = "slice_ref";
    public const string GapTable = "slice_gap";
    public const string AnchorTable = "slice_anchor";
    public const string MetaTable = "slice_meta";

    /// <summary>
    /// 各表列清单（门禁脚本的唯一列名来源：SELECT/INSERT 由本清单拼接；禁脚本另写一份）。
    /// 与 <see cref="Ddl"/> 的一致性由 DataSlice.Tests 断言（列名必须出现在 DDL 文本中）。
    /// </summary>
    public static string[] ChangeColumns { get; } = new[]
        { "seq", "commit_id", "src", "tbl", "key", "op", "prev_hash", "new_hash", "bytes", "at", "cause_json" };

    public static string[] BlobColumns { get; } = new[] { "hash", "codec", "data" };

    public static string[] HeadColumns { get; } = new[] { "tbl", "key", "hash", "seq" };

    public static string[] CommitColumns { get; } = new[]
        { "commit_id", "seq_lo", "seq_hi", "at", "cause_json", "parent", "kind" };

    public static string[] RefColumns { get; } = new[] { "scope", "name", "seq", "commit_id" };

    public static string[] AnchorColumns { get; } = new[] { "seq", "tbl", "key_count", "digest" };

    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS slice_change(
          seq        INTEGER PRIMARY KEY AUTOINCREMENT,
          commit_id  TEXT    NOT NULL,
          src        TEXT    NOT NULL DEFAULT '',
          tbl        TEXT    NOT NULL,
          key        TEXT    NOT NULL,
          op         INTEGER NOT NULL,
          prev_hash  TEXT,
          new_hash   TEXT,
          bytes      INTEGER NOT NULL DEFAULT 0,
          at         TEXT    NOT NULL,
          cause_json TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_slice_change_key    ON slice_change(tbl,key,seq);
        CREATE INDEX IF NOT EXISTS ix_slice_change_commit ON slice_change(commit_id);
        CREATE TABLE IF NOT EXISTS slice_blob(
          hash  TEXT PRIMARY KEY,
          codec TEXT NOT NULL,
          data  BLOB NOT NULL
        );
        CREATE TABLE IF NOT EXISTS slice_head(
          tbl TEXT NOT NULL, key TEXT NOT NULL, hash TEXT, seq INTEGER NOT NULL,
          PRIMARY KEY(tbl,key)
        );
        CREATE TABLE IF NOT EXISTS slice_commit(
          commit_id TEXT PRIMARY KEY, seq_lo INTEGER, seq_hi INTEGER,
          at TEXT, cause_json TEXT, parent TEXT, kind TEXT
        );
        CREATE TABLE IF NOT EXISTS slice_ref(
          scope TEXT NOT NULL, name TEXT NOT NULL, seq INTEGER NOT NULL, commit_id TEXT NOT NULL,
          PRIMARY KEY(scope,name)
        );
        CREATE TABLE IF NOT EXISTS slice_gap(
          seq_lo INTEGER NOT NULL, seq_hi INTEGER NOT NULL, reason TEXT NOT NULL, at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS slice_anchor(
          seq INTEGER NOT NULL, tbl TEXT NOT NULL, key_count INTEGER NOT NULL, digest TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS slice_meta(
          name TEXT PRIMARY KEY, value INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS slice_prune(
          seq_lo INTEGER NOT NULL, seq_hi INTEGER NOT NULL, cnt INTEGER NOT NULL,
          archive_path TEXT, at TEXT NOT NULL
        );
        """;

    /// <summary>建表（幂等）。</summary>
    public static void Ensure(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = Ddl;
        command.ExecuteNonQuery();
    }

    /// <summary>自抑制判定：账本自身表不捕获（递归捕获 = 0）。</summary>
    public static bool IsSliceTable(string? table)
        => !string.IsNullOrEmpty(table) && table.StartsWith("slice_", StringComparison.OrdinalIgnoreCase);

    /// <summary>表名安全校验（来自驱动回调，禁止拼接未校验标识符）。</summary>
    public static bool IsSafeIdentifier(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (!char.IsLetter(name[0]) && name[0] != '_') return false;
        foreach (var ch in name)
        {
            if (!char.IsLetterOrDigit(ch) && ch != '_') return false;
        }

        return true;
    }
}
