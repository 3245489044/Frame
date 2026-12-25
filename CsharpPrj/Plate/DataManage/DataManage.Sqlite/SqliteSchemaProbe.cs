using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 表存在性探针唯一实现（参数化查询，不拼接表名）。</summary>
public static class SqliteSchemaProbe
{
    public static bool TableExists(SQLiteConnection connection, string table)
        => TableExists(connection, table, null);

    public static bool TableExists(SQLiteConnection connection, string table, SQLiteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(table))
            throw new ArgumentException("表名不能为空", nameof(table));
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@name LIMIT 1;";
        command.Parameters.AddWithValue("@name", table);
        return command.ExecuteScalar() is not null;
    }

    public static bool TablesExist(SQLiteConnection connection, params string[] tables)
        => TablesExist(connection, null, tables);

    public static bool TablesExist(SQLiteConnection connection, SQLiteTransaction? transaction, params string[] tables)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (tables is null || tables.Length == 0) return true;
        if (tables.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("表名不能为空", nameof(tables));
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var placeholders = new List<string>(tables.Length);
        for (var i = 0; i < tables.Length; i++)
        {
            var name = "@t" + i;
            placeholders.Add(name);
            command.Parameters.AddWithValue(name, tables[i]);
        }
        command.CommandText =
            "SELECT COUNT(DISTINCT name) FROM sqlite_master WHERE type='table' AND name IN (" +
            string.Join(",", placeholders) + ");";
        var count = Convert.ToInt32(command.ExecuteScalar() ?? 0);
        return count >= tables.Distinct(StringComparer.Ordinal).Count();
    }

    public static IReadOnlyList<string> ListObjectNames(SQLiteConnection connection, string type, string? excludePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(type))
            throw new ArgumentException("对象类型不能为空", nameof(type));
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type=@type AND name NOT LIKE 'sqlite_%';";
        command.Parameters.AddWithValue("@type", type);
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var name = reader.GetString(0);
            if (!string.IsNullOrEmpty(excludePrefix) && name.StartsWith(excludePrefix!, StringComparison.Ordinal)) continue;
            names.Add(name);
        }
        return names;
    }

    public static bool ColumnExists(SQLiteConnection connection, string table, string column)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(table))
            throw new ArgumentException("表名不能为空", nameof(table));
        if (string.IsNullOrWhiteSpace(column))
            throw new ArgumentException("列名不能为空", nameof(column));
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM pragma_table_info(@table) WHERE name=@column LIMIT 1;";
        command.Parameters.AddWithValue("@table", table);
        command.Parameters.AddWithValue("@column", column);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>PRAGMA table_info 列名列表（按表列顺序；参数化表名）。</summary>
    public static IReadOnlyList<string> TableInfoColumnNames(SQLiteConnection connection, string table)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(table))
            throw new ArgumentException("表名不能为空", nameof(table));
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info(@table);";
        command.Parameters.AddWithValue("@table", table);
        using var reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0)) columns.Add(reader.GetString(0));
        }
        return columns;
    }

    public static bool TableExists(string databasePath, string table)
    {
        using var connection = SqliteConnectionFactory.Open(databasePath, new SqliteOpenOptions { ReadOnly = true });
        return TableExists(connection, table);
    }

    public static bool TablesExist(string databasePath, params string[] tables)
    {
        using var connection = SqliteConnectionFactory.Open(databasePath, new SqliteOpenOptions { ReadOnly = true });
        return TablesExist(connection, tables);
    }

    public static bool ColumnExists(string databasePath, string table, string column)
    {
        using var connection = SqliteConnectionFactory.Open(databasePath, new SqliteOpenOptions { ReadOnly = true });
        return ColumnExists(connection, table, column);
    }
}
