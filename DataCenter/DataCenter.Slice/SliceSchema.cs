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
    public const string CoverageGapTable = "slice_coverage_gap";
    public const string AnchorTable = "slice_anchor";
    public const string MetaTable = "slice_meta";
    public const string RowKeyTable = "slice_rowkey";

    /// <summary>
    /// 各表列清单（门禁脚本的唯一列名来源：SELECT/INSERT 由本清单拼接；禁脚本另写一份）。
    /// 与 <see cref="Ddl"/> 的一致性由 DataSlice.Tests 断言（列名必须出现在 DDL 文本中）。
    /// </summary>
    public static string[] ChangeColumns { get; } = new[]
        { "seq", "commit_id", "src", "tbl", "key", "op", "prev_hash", "new_hash", "bytes", "at", "cause_json",
          "scope_id", "segment_id", "ordinal", "actor_id" };

    public static string[] BlobColumns { get; } = new[] { "hash", "codec", "data" };

    public static string[] HeadColumns { get; } = new[] { "tbl", "key", "hash", "seq" };

    public static string[] CommitColumns { get; } = new[]
        { "commit_id", "seq_lo", "seq_hi", "at", "cause_json", "parent", "kind" };

    public static string[] RefColumns { get; } = new[] { "scope", "name", "seq", "commit_id" };

    public static string[] AnchorColumns { get; } = new[] { "seq", "tbl", "key_count", "digest" };

    /// <summary>覆盖缺口列清单（门禁/读面共用；唯一键 = (src,tbl,run_id)）。</summary>
    public static string[] CoverageColumns { get; } = new[]
    {
        "src", "tbl", "run_id", "first_seen_at", "last_seen_at", "commit_id", "cause", "occurrence_count", "status",
    };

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
          cause_json TEXT,
          scope_id   TEXT,
          segment_id TEXT,
          ordinal    INTEGER,
          actor_id   TEXT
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
        CREATE TABLE IF NOT EXISTS slice_coverage_gap(
          src              TEXT    NOT NULL,
          tbl              TEXT    NOT NULL,
          run_id           TEXT    NOT NULL DEFAULT '',
          first_seen_at    TEXT    NOT NULL,
          last_seen_at     TEXT    NOT NULL,
          commit_id        TEXT,
          cause            TEXT    NOT NULL,
          occurrence_count INTEGER NOT NULL DEFAULT 1,
          status           INTEGER NOT NULL DEFAULT 0,
          PRIMARY KEY(src,tbl,run_id)
        );
        CREATE INDEX IF NOT EXISTS ix_slice_coverage_open ON slice_coverage_gap(status,tbl);
        CREATE TABLE IF NOT EXISTS slice_anchor(
          seq INTEGER NOT NULL, tbl TEXT NOT NULL, key_count INTEGER NOT NULL, digest TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS slice_meta(
          name TEXT PRIMARY KEY, value INTEGER NOT NULL
        );
        -- 可选归档预留（E-06/U-2）：当前无 C# 写者；本表存在即「预留能力」，不构成「归档闭环已启用」。
        CREATE TABLE IF NOT EXISTS slice_prune(
          seq_lo INTEGER NOT NULL, seq_hi INTEGER NOT NULL, cnt INTEGER NOT NULL,
          archive_path TEXT, at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS slice_rowkey(
          tbl TEXT NOT NULL, rowid INTEGER NOT NULL, key TEXT NOT NULL, seq INTEGER NOT NULL,
          PRIMARY KEY(tbl,rowid)
        );
        """;

    /// <summary>坐标列（v2 追加；旧库经幂等 ALTER 补齐，旧行 NULL = 坐标未知）。</summary>
    public static string[] CoordinateColumns { get; } = { "scope_id", "segment_id", "ordinal", "actor_id" };

    /// <summary>建表（幂等）。旧库先补列，再建依赖列的索引（顺序不可交换）。</summary>
    public static void Ensure(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = Ddl;
            command.ExecuteNonQuery();
        }

        EnsureCoordinateColumns(connection);

        using (var indexes = connection.CreateCommand())
        {
            indexes.CommandText =
                "CREATE INDEX IF NOT EXISTS ix_slice_change_span ON slice_change(scope_id,ordinal,seq);" +
                "CREATE INDEX IF NOT EXISTS ix_slice_change_seg  ON slice_change(segment_id,seq);";
            indexes.ExecuteNonQuery();
        }
    }

    private static void EnsureCoordinateColumns(SQLiteConnection connection)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(slice_change);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(1)) existing.Add(reader.GetString(1));
            }
        }

        foreach (var column in CoordinateColumns)
        {
            if (existing.Contains(column)) continue;
            var type = string.Equals(column, "ordinal", StringComparison.OrdinalIgnoreCase) ? "INTEGER" : "TEXT";
            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE slice_change ADD COLUMN {column} {type};";
            alter.ExecuteNonQuery();
        }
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
