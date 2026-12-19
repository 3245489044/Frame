using System;
using System.Collections.Generic;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 行映射器：把位置索引读取封装在声明列数校验之后（列数不符即抛，防静默错位）。
/// </summary>
public sealed class SqliteRowMapper<T>
{
    private readonly SqliteTableMap _map;
    private readonly IReadOnlyList<SqliteColumn> _columns;
    private readonly Func<SqliteRow, T> _read;

    public SqliteRowMapper(SqliteTableMap map, Func<SqliteRow, T> read, IReadOnlyList<SqliteColumn>? columns = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(read);
        _map = map;
        _columns = columns ?? map.ReadColumns;
        _read = read;
    }

    public T Read(SqliteRow row)
    {
        if (row.FieldCount != _columns.Count)
            throw new InvalidOperationException(
                $"行映射列数不符：表 {_map.Table} 期望 {_columns.Count} 列（{string.Join(",", _columns.Select(c => c.Name))}），实际 {row.FieldCount} 列。");
        return _read(row);
    }
}
