using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Linq;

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

    public static long CountWhere(
        SQLiteConnection connection,
        string table,
        IEnumerable<SqlitePredicate>? predicates)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = new SqliteSelectBuilder().From(table).SelectCount();
        if (predicates is not null)
        {
            foreach (var predicate in predicates)
            {
                ArgumentNullException.ThrowIfNull(predicate);
                builder.Where(predicate);
            }
        }
        return SqliteStatementExecutor.ScalarLong(connection, builder.Build());
    }

    public static long CountWhere(SQLiteConnection connection, string table, SqlitePredicate predicate)
        => CountWhere(connection, table, new[] { predicate ?? throw new ArgumentNullException(nameof(predicate)) });

    public static long CountWhereEquals(SQLiteConnection connection, string table, string column, object? value)
        => CountWhere(connection, table, SqliteWhere.Eq(column, value));

    public static long CountWhereLike(SQLiteConnection connection, string table, string column, object? pattern)
        => CountWhere(connection, table, SqliteWhere.Like(column, pattern));

    public static long CountWhereIn(
        SQLiteConnection connection,
        string table,
        string column,
        IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return CountWhere(connection, table, SqliteWhere.In(column, values.ToArray()));
    }

    public static IReadOnlyDictionary<string, double> GroupDistribution(
        SQLiteConnection connection,
        string table,
        string column,
        SqlitePredicate? predicate = null,
        string fallback = "Unspecified",
        bool emptyAsFallback = true)
    {
        ArgumentNullException.ThrowIfNull(connection);
        SqliteIdentifier.Require(table, nameof(table));
        SqliteIdentifier.Require(column, nameof(column));
        var fallbackText = fallback ?? string.Empty;
        var keyExpression = SqliteExpression.Coalesce(
            SqliteExpression.Column(column),
            SqliteExpression.Text(fallbackText));
        var builder = new SqliteSelectBuilder()
            .From(table)
            .Select(keyExpression, "k")
            .Select(SqliteSelectItem.Count("c"))
            .GroupBy(keyExpression);
        if (predicate is not null) builder.Where(predicate);
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var row in SqliteStatementExecutor.Query(connection, builder.Build(), reader => (
                     Key: reader.IsNull(0) ? fallbackText : reader.Text(0),
                     Count: reader.IsNull(1) ? 0d : reader.Double(1))))
        {
            var key = row.Key;
            if (key.Length == 0 && emptyAsFallback) key = fallbackText;
            result[key] = row.Count;
        }
        return result;
    }

    public static string? MinText(
        SQLiteConnection connection,
        string table,
        string column,
        IEnumerable<SqlitePredicate>? predicates = null)
        => ScalarAggregateText(connection, table, "MIN", column, predicates);

    public static string? MaxText(
        SQLiteConnection connection,
        string table,
        string column,
        IEnumerable<SqlitePredicate>? predicates = null)
        => ScalarAggregateText(connection, table, "MAX", column, predicates);

    private static string? ScalarAggregateText(
        SQLiteConnection connection,
        string table,
        string function,
        string column,
        IEnumerable<SqlitePredicate>? predicates)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = new SqliteSelectBuilder()
            .From(table)
            .Select(SqliteSelectItem.Aggregate(function, column));
        if (predicates is not null)
        {
            foreach (var predicate in predicates)
            {
                ArgumentNullException.ThrowIfNull(predicate);
                builder.Where(predicate);
            }
        }
        var value = SqliteStatementExecutor.Scalar(connection, builder.Build());
        return value is null or DBNull ? null : SqliteValue.Text(value);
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

    public static IReadOnlyList<KeyValuePair<string, long>> GroupCount(
        SQLiteConnection connection,
        string table,
        SqliteExpression keyExpression,
        string countAlias = "n")
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(keyExpression);
        var statement = new SqliteSelectBuilder()
            .From(table)
            .Select(keyExpression, "k")
            .SelectCount(countAlias)
            .GroupBy(keyExpression)
            .OrderBy(keyExpression)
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
