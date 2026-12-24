using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>通用参数化写命令：Insert/Upsert；列清单与冲突策略由调用方提供，自动保持参数绑定。</summary>
public static class SqliteWriteCommands
{
    public static SqliteStatement BuildInsert(
        string table,
        IReadOnlyDictionary<string, object?> values,
        bool ignoreConflict = false)
    {
        ValidateValues(values, nameof(values));
        var builder = new SqliteInsertBuilder().Into(table);
        if (ignoreConflict) builder = builder.OrIgnore();
        foreach (var pair in values) builder.Value(pair.Key, pair.Value);
        return builder.Build();
    }

    public static int Insert(
        SQLiteConnection connection,
        string table,
        IReadOnlyDictionary<string, object?> values,
        bool ignoreConflict = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return SqliteStatementExecutor.Execute(connection, BuildInsert(table, values, ignoreConflict));
    }

    public static SqliteStatement BuildUpsert(
        string table,
        IReadOnlyDictionary<string, object?> values,
        IEnumerable<string> keyColumns,
        IEnumerable<string>? updateColumns = null)
    {
        ValidateValues(values, nameof(values));
        var keys = MaterializeColumns(keyColumns, nameof(keyColumns));
        EnsureKeysExist(values, keys);
        var updates = updateColumns is null
            ? values.Keys.Where(key => !keys.Contains(key, StringComparer.OrdinalIgnoreCase)).ToArray()
            : MaterializeColumns(updateColumns, nameof(updateColumns));
        if (updates.Length == 0)
            throw new ArgumentException("Upsert 更新列不能为空", nameof(updateColumns));

        var builder = new SqliteInsertBuilder().Into(table);
        foreach (var pair in values) builder.Value(pair.Key, pair.Value);
        builder.OnConflictUpdate(keys, updates);
        return builder.Build();
    }

    public static SqliteStatement BuildUpsert(
        string table,
        IReadOnlyDictionary<string, object?> values,
        IEnumerable<string> keyColumns,
        IEnumerable<SqliteConflictUpdate> conflictUpdates)
    {
        ValidateValues(values, nameof(values));
        var keys = MaterializeColumns(keyColumns, nameof(keyColumns));
        EnsureKeysExist(values, keys);
        ArgumentNullException.ThrowIfNull(conflictUpdates);
        var updates = conflictUpdates.ToArray();
        if (updates.Length == 0)
            throw new ArgumentException("Upsert 更新列不能为空", nameof(conflictUpdates));

        var builder = new SqliteInsertBuilder().Into(table);
        foreach (var pair in values) builder.Value(pair.Key, pair.Value);
        builder.OnConflictUpdate(keys, updates);
        return builder.Build();
    }

    public static int Upsert(
        SQLiteConnection connection,
        string table,
        IReadOnlyDictionary<string, object?> values,
        IEnumerable<string> keyColumns,
        IEnumerable<string>? updateColumns = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return SqliteStatementExecutor.Execute(connection,
            BuildUpsert(table, values, keyColumns, updateColumns));
    }

    public static int Upsert(
        SQLiteConnection connection,
        string table,
        IReadOnlyDictionary<string, object?> values,
        IEnumerable<string> keyColumns,
        IEnumerable<SqliteConflictUpdate> conflictUpdates)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return SqliteStatementExecutor.Execute(connection,
            BuildUpsert(table, values, keyColumns, conflictUpdates));
    }

    private static void ValidateValues(IReadOnlyDictionary<string, object?> values, string parameterName)
    {
        if (values is null || values.Count == 0)
            throw new ArgumentException("写命令列值不能为空", parameterName);
    }

    private static string[] MaterializeColumns(IEnumerable<string> columns, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(columns, parameterName);
        var result = columns
            .Where(column => !string.IsNullOrWhiteSpace(column))
            .Select(column => column.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (result.Length == 0)
            throw new ArgumentException("列清单不能为空", parameterName);
        return result;
    }

    private static void EnsureKeysExist(IReadOnlyDictionary<string, object?> values, string[] keys)
    {
        foreach (var key in keys)
        {
            if (!values.Keys.Any(column => string.Equals(column, key, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Upsert 冲突键不在列值中：" + key);
        }
    }
}
