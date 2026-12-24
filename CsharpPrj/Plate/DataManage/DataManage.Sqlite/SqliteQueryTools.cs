using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>常用查询聚合工具：行数、存在性、分组计数与列字节估算。</summary>
public static class SqliteQueryTools
{
    public static long CountRows(SQLiteConnection connection, string table)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = new SqliteSelectBuilder().From(table).SelectCount().Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }

    public static long CountWhere(
        SQLiteConnection connection,
        string table,
        Action<SqliteSelectBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new SqliteSelectBuilder().From(table).SelectCount();
        configure(builder);
        return SqliteStatementExecutor.ScalarLong(connection, builder.Build());
    }

    public static bool Exists(SQLiteConnection connection, string table, string keyColumn, object? value)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = new SqliteSelectBuilder()
            .From(table)
            .SelectCount()
            .WhereEquals(keyColumn, value)
            .Limit(1)
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement) > 0;
    }

    public static IReadOnlyList<KeyValuePair<string, long>> GroupCount(
        SQLiteConnection connection,
        string table,
        string column,
        string countAlias = "n")
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = new SqliteSelectBuilder()
            .From(table)
            .Select(column)
            .SelectCount(countAlias)
            .GroupBy(column)
            .OrderBy(column)
            .Build();
        return SqliteStatementExecutor.Query(connection, statement,
            row => new KeyValuePair<string, long>(row.Text(0), row.Long(1)));
    }

    public static long SumColumnBytes(SQLiteConnection connection, string table, string column)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var expression = SqliteExpression.Length(SqliteExpression.CastBlob(SqliteExpression.Column(column)));
        var statement = new SqliteSelectBuilder()
            .From(table)
            .Select(SqliteSelectItem.Sum(expression, "bytes", coalesceZero: true))
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }
}
