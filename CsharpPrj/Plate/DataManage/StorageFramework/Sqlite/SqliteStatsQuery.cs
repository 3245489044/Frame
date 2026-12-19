using System;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>统计配方：Count/Sum/Min/Max/DistinctCount 的组合构造（只组装既有构造器）。</summary>
public static class SqliteStatsQuery
{
    public static void AddCount(SqliteSelectBuilder builder, string? alias = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.SelectCount(alias);
    }

    public static void AddSum(SqliteSelectBuilder builder, string column, string? alias = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Select(SqliteSelectItem.Sum(column, alias, coalesceZero: true));
    }

    public static void AddMin(SqliteSelectBuilder builder, string column, string? alias = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Select(SqliteSelectItem.Aggregate("MIN", column, alias));
    }

    public static void AddMax(SqliteSelectBuilder builder, string column, string? alias = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Select(SqliteSelectItem.Aggregate("MAX", column, alias));
    }

    /// <summary>MIN 与 MAX 两列（顺序固定：先 MIN 后 MAX）。</summary>
    public static void AddMinMax(SqliteSelectBuilder builder, string column)
    {
        AddMin(builder, column);
        AddMax(builder, column);
    }

    /// <summary>COUNT(DISTINCT col) 单条 SQL（空集得 0）。</summary>
    public static long DistinctCount(SQLiteConnection connection, string table, string column)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = new SqliteSelectBuilder().From(table).SelectCountDistinct(column).Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }
}
