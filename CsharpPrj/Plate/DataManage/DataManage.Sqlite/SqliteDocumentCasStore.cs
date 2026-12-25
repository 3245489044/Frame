using System;
using System.Collections.Generic;
using System.Globalization;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>键值文档表声明：表名、键列、文档列与可选自增列由宿主提供。</summary>
public sealed record SqliteDocumentTable(
    string Table,
    string KeyColumn = "NodeKey",
    string DocColumn = "Doc",
    string IdColumn = "Id");

/// <summary>
/// 键值文档 CAS 存储：幂等建表、按键读取、首次占键、文档全值 CAS 与条件删除。
/// 只处理字符串文档，不包含业务 JSON 语义或租约状态机。
/// </summary>
public sealed class SqliteDocumentCasStore
{
    private readonly IDbCommandExecutor _executor;
    private readonly string _table;
    private readonly string _keyColumn;
    private readonly string _docColumn;
    private readonly string _idColumn;

    public SqliteDocumentCasStore(IDbCommandExecutor executor, SqliteDocumentTable table)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        ArgumentNullException.ThrowIfNull(table);
        _table = Quote(table.Table, nameof(table));
        _keyColumn = Quote(table.KeyColumn, nameof(table));
        _docColumn = Quote(table.DocColumn, nameof(table));
        _idColumn = Quote(table.IdColumn, nameof(table));
    }

    public void EnsureTable()
    {
        var sql = $"CREATE TABLE IF NOT EXISTS {_table} (" +
                  $"{_idColumn} INTEGER PRIMARY KEY AUTOINCREMENT, " +
                  $"{_keyColumn} TEXT NOT NULL UNIQUE, " +
                  $"{_docColumn} TEXT NOT NULL);";
        _executor.ExecuteNonQuery(sql);
    }

    public bool InsertIfAbsent(string key, string doc)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(doc);
        var sql = $"INSERT OR IGNORE INTO {_table} ({_keyColumn}, {_docColumn}) VALUES (@key, @doc);";
        return _executor.ExecuteNonQuery(sql, Parameters(("@key", key), ("@doc", doc))) == 1;
    }

    public string? Read(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var sql = $"SELECT {_docColumn} FROM {_table} WHERE {_keyColumn}=@key LIMIT 1;";
        var rows = _executor.ExecuteQuery(sql, Parameters(("@key", key)));
        if (rows.Count == 0) return null;
        return ReadDocumentValue(rows[0]);
    }

    public bool CompareAndSwap(string key, string expectedDoc, string updatedDoc)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(expectedDoc);
        ArgumentNullException.ThrowIfNull(updatedDoc);
        var sql = $"UPDATE {_table} SET {_docColumn}=@updated " +
                  $"WHERE {_keyColumn}=@key AND {_docColumn}=@expected;";
        return _executor.ExecuteNonQuery(sql,
            Parameters(("@key", key), ("@expected", expectedDoc), ("@updated", updatedDoc))) == 1;
    }

    public bool DeleteIfMatches(string key, string expectedDoc)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(expectedDoc);
        var sql = $"DELETE FROM {_table} WHERE {_keyColumn}=@key AND {_docColumn}=@expected;";
        return _executor.ExecuteNonQuery(sql,
            Parameters(("@key", key), ("@expected", expectedDoc))) == 1;
    }

    private string? ReadDocumentValue(IReadOnlyDictionary<string, object> row)
    {
        foreach (var pair in row)
        {
            if (string.Equals(pair.Key, _docColumn.Trim('[', ']'), StringComparison.OrdinalIgnoreCase))
                return pair.Value is null ? null : Convert.ToString(pair.Value, CultureInfo.InvariantCulture);
        }
        return row.TryGetValue(_docColumn, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;
    }

    private static Dictionary<string, object> Parameters(params (string Key, object Value)[] values)
    {
        var parameters = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values) parameters[key] = value;
        return parameters;
    }

    private static string Quote(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("SQL 标识符不能为空", paramName);
        foreach (var c in value)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-'))
                throw new ArgumentException($"非法 SQL 标识符：{value}", paramName);
        }
        return "[" + value + "]";
    }
}
