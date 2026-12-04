using System;
using System.Collections.Generic;
using System.Data.SQLite;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 绑定调用方现有连接的同步 SQLite 执行器。不打开、不关闭、不释放连接，也不改变连接路由；
/// 调用方必须保证连接只在其所属的单写 worker 或只读上下文中使用。
/// </summary>
public sealed class SqliteConnectionSession : IDbCommandExecutor
{
    private readonly SQLiteConnection _connection;

    public SqliteConnectionSession(SQLiteConnection connection)
        => _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    public SQLiteCommand CreateCommand(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    public int ExecuteNonQuery(string sql, IDictionary<string, object>? parameters = null)
    {
        using var command = CreateCommand(sql).AddRange(parameters);
        return command.ExecuteNonQuery();
    }

    public long ExecuteInsertReturningId(string sql, IDictionary<string, object>? parameters = null)
    {
        using var command = CreateCommand(sql).AddRange(parameters);
        command.ExecuteNonQuery();

        using var idCommand = CreateCommand("SELECT last_insert_rowid();");
        return SqliteValue.Long(idCommand.ExecuteScalar());
    }

    public object? ExecuteScalar(string sql, IDictionary<string, object>? parameters = null)
    {
        using var command = CreateCommand(sql).AddRange(parameters);
        var value = command.ExecuteScalar();
        return SqliteValue.IsNull(value) ? null : value;
    }

    public IReadOnlyList<IReadOnlyDictionary<string, object>> ExecuteQuery(
        string sql,
        IDictionary<string, object>? parameters = null)
    {
        using var command = CreateCommand(sql).AddRange(parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<IReadOnlyDictionary<string, object>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var value = reader.GetValue(i);
                row[reader.GetName(i)] = SqliteValue.IsNull(value) ? null! : value;
            }

            rows.Add(row);
        }

        return rows;
    }

    public IReadOnlyList<T> Query<T>(
        string sql,
        Func<SqliteRow, T> map,
        IDictionary<string, object>? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        using var command = CreateCommand(sql).AddRange(parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(new SqliteRow(reader)));
        }

        return rows;
    }
}
