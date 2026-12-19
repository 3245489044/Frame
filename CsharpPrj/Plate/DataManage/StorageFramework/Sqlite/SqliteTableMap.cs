using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 表映射（列清单唯一真源）：声明表名、冲突键、写列与读列；
/// <see cref="Validate"/> 与 PRAGMA table_info 对账（缺列/类型不符即抛，不静默）。
/// </summary>
public sealed class SqliteTableMap
{
    public SqliteTableMap(
        string table,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<SqliteColumn> columns,
        IReadOnlyList<string>? readColumns = null)
    {
        if (string.IsNullOrWhiteSpace(table))
            throw new ArgumentException("表名不能为空", nameof(table));
        ArgumentNullException.ThrowIfNull(keyColumns);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
            throw new ArgumentException("列清单不能为空", nameof(columns));
        if (keyColumns.Count == 0)
            throw new ArgumentException("冲突键不能为空", nameof(keyColumns));

        var duplicate = columns
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"列名重复：{duplicate.Key}", nameof(columns));

        Table = table;
        Columns = columns.ToArray();
        KeyColumns = keyColumns
            .Select(k => FindColumn(k) ?? throw new ArgumentException($"冲突键列不存在：{k}", nameof(keyColumns)))
            .ToArray();
        ReadColumns = readColumns is null || readColumns.Count == 0
            ? Columns
            : readColumns
                .Select(c => Columns.FirstOrDefault(x => string.Equals(x.Name, c, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"读列不存在：{c}", nameof(readColumns)))
                .ToArray();
    }

    public string Table { get; }

    /// <summary>冲突键（复合键按声明顺序）。</summary>
    public IReadOnlyList<string> KeyColumns { get; }

    /// <summary>写列（insert/upsert 顺序 = 此序）。</summary>
    public IReadOnlyList<SqliteColumn> Columns { get; }

    /// <summary>读列（默认 = Columns；List 可只读子集）。</summary>
    public IReadOnlyList<SqliteColumn> ReadColumns { get; }

    public string? FindColumn(string name)
        => Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Name;

    public IEnumerable<string> UpdateColumns()
        => Columns.Select(c => c.Name)
            .Where(n => !KeyColumns.Contains(n, StringComparer.OrdinalIgnoreCase));

    public void Validate(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!SqliteSchemaProbe.TableExists(connection, Table))
            throw new InvalidOperationException($"表不存在：{Table}");

        var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name, type FROM pragma_table_info(@table);";
            command.Parameters.AddWithValue("@table", Table);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0)) continue;
                actual[reader.GetString(0)] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            }
        }

        foreach (var column in Columns)
        {
            if (!actual.TryGetValue(column.Name, out var declaredType))
                throw new InvalidOperationException($"表 {Table} 缺列：{column.Name}");
            if (!string.IsNullOrWhiteSpace(declaredType) && !KindMatches(column.Kind, declaredType))
                throw new InvalidOperationException(
                    $"表 {Table} 列 {column.Name} 类型不符：声明 {column.Kind}，实际 {declaredType}");
        }
    }

    private static bool KindMatches(SqliteColumnKind kind, string declaredType)
    {
        var text = declaredType.ToUpperInvariant();
        return kind switch
        {
            SqliteColumnKind.Integer => text.Contains("INT"),
            SqliteColumnKind.Text => text.Contains("CHAR") || text.Contains("TEXT") || text.Contains("CLOB"),
            SqliteColumnKind.Real => text.Contains("REAL") || text.Contains("FLOA") || text.Contains("DOUB")
                                     || text.Contains("NUM") || text.Contains("DEC"),
            SqliteColumnKind.Blob => text.Contains("BLOB"),
            _ => false,
        };
    }
}
