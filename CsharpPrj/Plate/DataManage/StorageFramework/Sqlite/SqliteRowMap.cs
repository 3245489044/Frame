using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 命名式列映射：声明读列 → 序号缓存，基于 <see cref="SqliteRow"/> 按列名读取；
/// 不依赖 SELECT * 的隐含顺序，不包含任何业务列名。
/// </summary>
public sealed class SqliteRowMap
{
    private readonly string[] _columns;
    private readonly Dictionary<string, int> _ordinals;

    private SqliteRowMap(IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var list = new List<string>();
        var ordinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in columns)
        {
            if (string.IsNullOrWhiteSpace(raw))
                throw new ArgumentException("列名不能为空", nameof(columns));
            var name = raw.Trim();
            if (!ordinals.TryAdd(name, list.Count))
                throw new ArgumentException($"列名重复：{name}", nameof(columns));
            list.Add(name);
        }
        if (list.Count == 0)
            throw new ArgumentException("列清单不能为空", nameof(columns));
        _columns = list.ToArray();
        _ordinals = ordinals;
    }

    public static SqliteRowMap FromColumns(params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return new SqliteRowMap(columns);
    }

    public static SqliteRowMap FromColumns(IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return new SqliteRowMap(columns);
    }

    public static SqliteRowMap FromTableMap(SqliteTableMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new SqliteRowMap(map.ReadColumns.Select(static c => c.Name));
    }

    public static SqliteRowMap FromReader(SQLiteDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var columns = new string[reader.FieldCount];
        for (var i = 0; i < columns.Length; i++) columns[i] = reader.GetName(i);
        return new SqliteRowMap(columns);
    }

    public int ColumnCount => _columns.Length;

    public IReadOnlyList<string> Columns => _columns;

    public bool TryGetOrdinal(string column, out int ordinal)
    {
        if (string.IsNullOrWhiteSpace(column))
        {
            ordinal = -1;
            return false;
        }
        return _ordinals.TryGetValue(column.Trim(), out ordinal);
    }

    public int OrdinalOf(string column)
    {
        if (TryGetOrdinal(column, out var ordinal)) return ordinal;
        throw new InvalidOperationException(
            $"结果集未包含列 {column}；实际列：{string.Join(",", _columns)}");
    }

    public bool HasExtraColumns(SqliteRow row) => row.FieldCount > _columns.Length;

    public bool IsNull(SqliteRow row, string column) => row.IsNull(Ordinal(row, column));

    public long Long(SqliteRow row, string column) => row.Long(Ordinal(row, column));

    public int Int32(SqliteRow row, string column) => row.Int32(Ordinal(row, column));

    public long? NullableLong(SqliteRow row, string column)
    {
        var ordinal = Ordinal(row, column);
        return row.IsNull(ordinal) ? null : row.Long(ordinal);
    }

    public double Double(SqliteRow row, string column) => row.Double(Ordinal(row, column));

    public double? NullableDouble(SqliteRow row, string column)
    {
        var ordinal = Ordinal(row, column);
        return row.IsNull(ordinal) ? null : row.Double(ordinal);
    }

    public string Text(SqliteRow row, string column) => row.Text(Ordinal(row, column));

    public string? NullableText(SqliteRow row, string column) => row.NullableText(Ordinal(row, column));

    public byte[]? Bytes(SqliteRow row, string column) => row.Bytes(Ordinal(row, column));

    public DateTimeOffset DateTimeOffset(SqliteRow row, string column)
        => row.DateTimeOffset(Ordinal(row, column));

    private int Ordinal(SqliteRow row, string column)
    {
        var ordinal = OrdinalOf(column);
        if (ordinal >= row.FieldCount)
            throw new InvalidOperationException(
                $"结果集列数 {row.FieldCount} 小于映射列 {column} 的序号 {ordinal + 1}；实际列：{string.Join(",", _columns)}");
        return ordinal;
    }
}

/// <summary>
/// <see cref="SQLiteDataReader"/> 的命名式读取包装：构造时缓存列名 → 序号，
/// 供既有按序号 Get* 的读取器逐步迁移；不包含任何业务列名。
/// </summary>
public sealed class SqliteDataReaderMap
{
    private readonly SQLiteDataReader _reader;
    private readonly SqliteRowMap _map;

    private SqliteDataReaderMap(SQLiteDataReader reader)
    {
        _reader = reader;
        _map = SqliteRowMap.FromReader(reader);
    }

    public static SqliteDataReaderMap FromReader(SQLiteDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new SqliteDataReaderMap(reader);
    }

    public int FieldCount => _map.ColumnCount;

    public IReadOnlyList<string> Columns => _map.Columns;

    public int OrdinalOf(string column) => _map.OrdinalOf(column);

    public bool IsNull(string column) => _reader.IsDBNull(OrdinalOf(column));

    public long Long(string column) => SqliteValue.Long(Value(column));

    public int Int32(string column) => (int)Long(column);

    public long? NullableLong(string column)
    {
        var ordinal = OrdinalOf(column);
        return _reader.IsDBNull(ordinal) ? null : SqliteValue.Long(_reader.GetValue(ordinal));
    }

    public double Double(string column) => SqliteValue.Double(Value(column));

    public double? NullableDouble(string column)
    {
        var ordinal = OrdinalOf(column);
        return _reader.IsDBNull(ordinal) ? null : SqliteValue.Double(_reader.GetValue(ordinal));
    }

    public string Text(string column) => SqliteValue.Text(Value(column));

    public string? NullableText(string column) => SqliteValue.NullableText(Value(column));

    public byte[]? Bytes(string column) => SqliteValue.Bytes(Value(column));

    public DateTimeOffset DateTimeOffset(string column) => SqliteValue.DateTimeOffset(Value(column));

    private object Value(string column) => _reader.GetValue(OrdinalOf(column));
}
