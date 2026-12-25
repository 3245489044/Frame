using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>只读事实查询执行：由调用方提供 <see cref="SqliteSelectBuilder"/> 工厂，统一标量/计数/行结果与安全降级。</summary>
public static class SqliteFactQuery
{
    public static object? Scalar(SQLiteConnection connection, Func<SqliteSelectBuilder> queryFactory)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(queryFactory);
        var builder = queryFactory() ?? throw new InvalidOperationException("事实查询工厂返回空构造器");
        return SqliteStatementExecutor.Scalar(connection, builder.Build());
    }

    public static object? TryScalar(
        SQLiteConnection connection,
        Func<SqliteSelectBuilder> queryFactory,
        object? fallback = null)
    {
        try { return Scalar(connection, queryFactory); }
        catch { return fallback; }
    }

    public static long ScalarLong(SQLiteConnection connection, Func<SqliteSelectBuilder> queryFactory)
        => SqliteValue.Long(Scalar(connection, queryFactory));

    public static long TryScalarLong(
        SQLiteConnection connection,
        Func<SqliteSelectBuilder> queryFactory,
        long fallback = 0L)
    {
        try { return ScalarLong(connection, queryFactory); }
        catch { return fallback; }
    }

    public static int ScalarInt(SQLiteConnection connection, Func<SqliteSelectBuilder> queryFactory)
        => (int)ScalarLong(connection, queryFactory);

    public static string? ScalarText(SQLiteConnection connection, Func<SqliteSelectBuilder> queryFactory)
    {
        var value = Scalar(connection, queryFactory);
        return value is null ? null : SqliteValue.Text(value);
    }

    public static long Count(SQLiteConnection connection, Func<SqliteSelectBuilder> queryFactory)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(queryFactory);
        var builder = queryFactory() ?? throw new InvalidOperationException("事实查询工厂返回空构造器");
        return SqliteStatementExecutor.ScalarLong(connection, builder.SelectCount().Build());
    }

    public static IReadOnlyList<Dictionary<string, object?>> Rows(
        SQLiteConnection connection,
        Func<SqliteSelectBuilder> queryFactory)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(queryFactory);
        var builder = queryFactory() ?? throw new InvalidOperationException("事实查询工厂返回空构造器");
        return SqliteStatementExecutor.QueryRows(connection, builder.Build());
    }

    public static Dictionary<string, object?> FirstRow(
        SQLiteConnection connection,
        Func<SqliteSelectBuilder> queryFactory)
        => Rows(connection, queryFactory).FirstOrDefault()
           ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
}

public sealed record SqliteAuditCheck(string Code, Func<SqliteSelectBuilder> QueryFactory, string IdColumn);

public sealed record SqliteAuditCheckOutcome(string Code, SqliteAuditSample Sample);

/// <summary>批量检查执行器：以“检查码 + 查询工厂 + 样本列”驱动 CountAndSample，统一样本数量与异常降级口径。</summary>
public static class SqliteAuditRunner
{
    public static IReadOnlyList<SqliteAuditCheckOutcome> Run(
        SQLiteConnection connection,
        IEnumerable<SqliteAuditCheck> checks,
        int maxSamples = 0)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(checks);
        var results = new List<SqliteAuditCheckOutcome>();
        foreach (var check in checks)
        {
            ArgumentNullException.ThrowIfNull(check);
            var sample = SqliteAuditQueries.CountAndSample(
                connection, check.QueryFactory, check.IdColumn, maxSamples);
            results.Add(new SqliteAuditCheckOutcome(check.Code, sample));
        }
        return results;
    }
}
