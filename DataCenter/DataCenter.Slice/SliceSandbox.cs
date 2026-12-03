using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>
/// 回放目标载体（只读副本）：把切片点的键状态写进独立库的目标表，供候选隔离/冒烟读取。
/// 目标库与业务库解耦（禁在诊断相位调用：会写目标文件——那是验证/使用相位的事）。
/// </summary>
public sealed class SqliteSliceMaterializeSink : ISliceMaterializeSink, IDisposable
{
    public const string TableName = "slice_materialized";

    private const string Ddl =
        "CREATE TABLE IF NOT EXISTS slice_materialized(" +
        "tbl TEXT NOT NULL, key TEXT NOT NULL, doc BLOB NOT NULL, PRIMARY KEY(tbl,key));";

    private readonly SQLiteConnection _connection;
    private readonly List<string> _tables = new();
    private readonly HashSet<string> _tableSet = new(StringComparer.Ordinal);

    public SqliteSliceMaterializeSink(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) throw new ArgumentException("目标路径不能为空。", nameof(targetPath));
        var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        _connection = new SQLiteConnection("Data Source=" + targetPath + ";");
        _connection.Open();
        using var command = _connection.CreateCommand();
        command.CommandText = Ddl;
        command.ExecuteNonQuery();
    }

    public string TargetPath => _connection.FileName;

    /// <summary>已写入的表集合（冒烟/对账用）。</summary>
    public IReadOnlyList<string> Tables => _tables;

    public int Written { get; private set; }

    public void Write(string table, string key, byte[] content)
    {
        using var command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO slice_materialized(tbl,key,doc) VALUES(@t,@k,@d) " +
            "ON CONFLICT(tbl,key) DO UPDATE SET doc=excluded.doc;";
        command.Parameters.AddWithValue("@t", table);
        command.Parameters.AddWithValue("@k", key);
        command.Parameters.AddWithValue("@d", content);
        command.ExecuteNonQuery();

        if (_tableSet.Add(table)) _tables.Add(table);
        Written++;
    }

    public void Dispose()
    {
        try { _connection.Close(); }
        finally { _connection.Dispose(); }
    }
}

/// <summary>回放/候选隔离的结构化结果（裁决语义仍归宿主：本层只给事实）。</summary>
public sealed record SliceSandboxResult(bool Ok, string? Reason, int KeysWritten, string? Path, IReadOnlyList<string> Tables);

/// <summary>
/// 回放沙箱（S-P3/S-P4 原语）：把切片点回放到临时库；候选隔离 = 回放 → 目标库 → 用完丢弃。
/// 只依赖内核端口与只读载体，不接触业务库写权。
/// </summary>
public static class SliceSandbox
{
    /// <summary>回放到临时库（失败即清理，不留残余）。</summary>
    public static SliceSandboxResult MaterializeToTemp(string sourceConnectionString, long seq, ISliceReader? reader = null)
    {
        var readerImpl = reader ?? SqlSliceReadStore.CreateReader(sourceConnectionString);
        var path = Path.Combine(Path.GetTempPath(), "slice-materialized-" + Guid.NewGuid().ToString("N") + ".db");

        SliceMaterializeResult result;
        IReadOnlyList<string> tables;
        var sink = new SqliteSliceMaterializeSink(path);
        try
        {
            result = readerImpl.Materialize(seq, sink);
            tables = sink.Tables.ToList();
        }
        finally
        {
            sink.Dispose();
        }

        if (!result.Ok)
        {
            Discard(path);
            return new SliceSandboxResult(false, result.Reason, result.KeysWritten, null, Array.Empty<string>());
        }

        return new SliceSandboxResult(true, null, result.KeysWritten, path, tables);
    }

    /// <summary>区间结构差异（含 Gap ⇒ 不可判定），供候选裁决取事实。</summary>
    public static SliceDiff Diff(string sourceConnectionString, long fromExclusive, long toInclusive, ISliceReader? reader = null)
        => (reader ?? SqlSliceReadStore.CreateReader(sourceConnectionString)).Diff(fromExclusive, toInclusive);

    /// <summary>丢弃临时回放库（失败可见：交给调用方记录，不静默吞）。</summary>
    public static bool Discard(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
