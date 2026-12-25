using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>执行 <see cref="SqliteStatement"/> 的统一入口：参数绑定、标量/行映射/非查询执行。</summary>
public static class SqliteStatementExecutor
{
    public static int Execute(SQLiteConnection connection, SqliteStatement statement)
        => Execute(connection, statement, transaction: null);

    public static int Execute(
        SQLiteConnection connection,
        SqliteStatement statement,
        SQLiteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(statement);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Sql;
        command.AddRange(statement.Parameters);
        return command.ExecuteNonQuery();
    }

    public static object? Scalar(SQLiteConnection connection, SqliteStatement statement)
        => Scalar(connection, statement, transaction: null);

    public static object? Scalar(
        SQLiteConnection connection,
        SqliteStatement statement,
        SQLiteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(statement);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Sql;
        command.AddRange(statement.Parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : value;
    }

    public static long ScalarLong(SQLiteConnection connection, SqliteStatement statement)
        => ScalarLong(connection, statement, transaction: null);

    public static long ScalarLong(
        SQLiteConnection connection,
        SqliteStatement statement,
        SQLiteTransaction? transaction)
        => SqliteValue.Long(Scalar(connection, statement, transaction));

    public static int ScalarInt(SQLiteConnection connection, SqliteStatement statement)
        => ScalarInt(connection, statement, transaction: null);

    public static int ScalarInt(
        SQLiteConnection connection,
        SqliteStatement statement,
        SQLiteTransaction? transaction)
        => (int)SqliteValue.Long(Scalar(connection, statement, transaction));

    public static string ScalarText(SQLiteConnection connection, SqliteStatement statement)
        => ScalarText(connection, statement, transaction: null);

    public static string ScalarText(
        SQLiteConnection connection,
        SqliteStatement statement,
        SQLiteTransaction? transaction)
        => SqliteValue.Text(Scalar(connection, statement, transaction));

    public static long LastInsertRowId(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_insert_rowid();";
        return SqliteValue.Long(command.ExecuteScalar());
    }

    public static IReadOnlyList<T> Query<T>(
        SQLiteConnection connection,
        SqliteStatement statement,
        Func<SqliteRow, T> map)
        => Query(connection, statement, map, transaction: null);

    public static IReadOnlyList<T> Query<T>(
        SQLiteConnection connection,
        SqliteStatement statement,
        Func<SqliteRow, T> map,
        SQLiteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(map);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Sql;
        command.AddRange(statement.Parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(new SqliteRow(reader)));
        return rows;
    }

    public static IReadOnlyList<Dictionary<string, object?>> QueryRows(
        SQLiteConnection connection,
        SqliteStatement statement)
        => QueryRows(connection, statement, transaction: null);

    public static IReadOnlyList<Dictionary<string, object?>> QueryRows(
        SQLiteConnection connection,
        SqliteStatement statement,
        SQLiteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(statement);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Sql;
        command.AddRange(statement.Parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var value = reader.GetValue(i);
                row[reader.GetName(i)] = value is null or DBNull ? null : value;
            }
            rows.Add(row);
        }
        return rows;
    }
}
