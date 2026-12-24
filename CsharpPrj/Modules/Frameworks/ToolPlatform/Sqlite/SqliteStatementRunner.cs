using System;
using System.Collections.Generic;
using System.Data.SQLite;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>参数化 SQL 执行入口：直接委托 Frame SQLite 语句内核，替代裸 SQLiteCommand。</summary>
public static class SqliteStatementRunner
{
    private static SqliteStatement StatementCore(string sql, IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in parameters) copy[pair.Key] = pair.Value ?? DBNull.Value;
        return new SqliteStatement(sql, copy);
    }

    private static SqliteStatement StatementCore(string sql, params (string Name, object? Value)[] ps)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ps is not null)
        {
            foreach (var pair in ps) parameters[pair.Name] = pair.Value ?? DBNull.Value;
        }
        return new SqliteStatement(sql, parameters);
    }

    public static SqliteStatement Statement(string sql, params (string Name, object? Value)[] ps)
        => StatementCore(sql, ps);

    public static SqliteStatement Statement(string sql, IReadOnlyDictionary<string, object?> parameters)
        => StatementCore(sql, parameters);

    public static int Execute(SQLiteConnection connection, string sql, params (string Name, object? Value)[] ps)
        => SqliteStatementExecutor.Execute(connection, StatementCore(sql, ps));

    public static int Execute(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.Execute(connection, statement);

    public static object? Scalar(SQLiteConnection connection, string sql, params (string Name, object? Value)[] ps)
        => SqliteStatementExecutor.Scalar(connection, StatementCore(sql, ps));

    public static object? Scalar(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.Scalar(connection, statement);

    public static long ScalarLong(SQLiteConnection connection, string sql, params (string Name, object? Value)[] ps)
        => SqliteStatementExecutor.ScalarLong(connection, StatementCore(sql, ps));

    public static long ScalarLong(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.ScalarLong(connection, statement);

    public static int ScalarInt(SQLiteConnection connection, string sql, params (string Name, object? Value)[] ps)
        => SqliteStatementExecutor.ScalarInt(connection, StatementCore(sql, ps));

    public static int ScalarInt(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.ScalarInt(connection, statement);

    public static string ScalarText(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.ScalarText(connection, statement);

    public static IReadOnlyList<Dictionary<string, object?>> Query(SQLiteConnection connection, string sql, params (string Name, object? Value)[] ps)
        => SqliteStatementExecutor.QueryRows(connection, StatementCore(sql, ps));

    public static IReadOnlyList<Dictionary<string, object?>> Query(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.QueryRows(connection, statement);

    public static IReadOnlyList<Dictionary<string, object?>> QueryRows(SQLiteConnection connection, SqliteStatement statement)
        => SqliteStatementExecutor.QueryRows(connection, statement);

    public static IReadOnlyList<T> Query<T>(SQLiteConnection connection, SqliteStatement statement, Func<SqliteRow, T> map)
        => SqliteStatementExecutor.Query(connection, statement, map);

    public static long LastInsertRowId(SQLiteConnection connection)
        => SqliteStatementExecutor.LastInsertRowId(connection);
}
