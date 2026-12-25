using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 引用关系声明：源表的引用列指向目标表主键；支持直接引用与“前缀 + 目标键”组合引用。
/// 谓词中的别名固定为源 <c>s</c>、目标 <c>t</c>。
/// </summary>
public sealed record SqliteReferenceLink(
    string SourceTable,
    string SourceKeyColumn,
    string ReferenceColumn,
    string TargetTable,
    string TargetKeyColumn,
    string ReferencePrefix = "");

/// <summary>
/// 通用关系完整性审计：孤儿引用、悬空引用、跨表状态不一致与重复键分组。
/// 只组装参数化 SQL，不包含业务表名/列名/状态值。
/// </summary>
public static class SqliteIntegrityAudit
{
    public const string SourceAlias = "s";
    public const string TargetAlias = "t";

    public static SqliteExpression SourceReferenceTargetKeyExpression(SqliteReferenceLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var prefix = link.ReferencePrefix ?? string.Empty;
        var reference = SqliteExpression.Column($"{SourceAlias}.{link.ReferenceColumn}");
        return prefix.Length == 0
            ? reference
            : SqliteExpression.Substr(reference, prefix.Length + 1);
    }

    public static SqliteSelectBuilder BuildUnreferencedTargetsSelect(
        SqliteReferenceLink link,
        IEnumerable<SqlitePredicate>? targetFilters = null,
        IEnumerable<SqlitePredicate>? sourceFilters = null)
    {
        ValidateLink(link);
        var exists = new SqliteSelectBuilder()
            .From(link.SourceTable, SourceAlias)
            .Select(SqliteExpression.Number(1))
            .Where(BuildLinkPredicate(link));
        AddPredicates(exists, sourceFilters);

        var main = new SqliteSelectBuilder()
            .From(link.TargetTable, TargetAlias)
            .Where(new SqliteExistsPredicate(exists, Negated: true));
        AddPredicates(main, targetFilters);
        return main;
    }

    public static long CountUnreferencedTargets(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        IEnumerable<SqlitePredicate>? targetFilters = null,
        IEnumerable<SqlitePredicate>? sourceFilters = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = BuildUnreferencedTargetsSelect(link, targetFilters, sourceFilters)
            .SelectCount()
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }

    public static IReadOnlyList<T> QueryUnreferencedTargets<T>(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? targetFilters,
        IEnumerable<SqlitePredicate>? sourceFilters,
        int? limit,
        Func<SqliteRow, T> map)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = BuildUnreferencedTargetsSelect(link, targetFilters, sourceFilters);
        AddSelectItems(builder, selectItems);
        if (limit.HasValue) builder.Limit(limit.Value);
        return SqliteStatementExecutor.Query(connection, builder.Build(), map);
    }

    public static void ForEachUnreferencedTarget(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? targetFilters,
        IEnumerable<SqlitePredicate>? sourceFilters,
        int? limit,
        Action<SqliteRow> visit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(visit);
        var builder = BuildUnreferencedTargetsSelect(link, targetFilters, sourceFilters);
        AddSelectItems(builder, selectItems);
        if (limit.HasValue) builder.Limit(limit.Value);
        ExecuteEach(connection, builder.Build(), visit);
    }

    public static SqliteSelectBuilder BuildDanglingReferencesSelect(
        SqliteReferenceLink link,
        IEnumerable<SqlitePredicate>? sourceFilters = null,
        IEnumerable<SqlitePredicate>? targetFilters = null)
    {
        ValidateLink(link);
        var prefix = link.ReferencePrefix ?? string.Empty;
        var targetKey = SourceReferenceTargetKeyExpression(link);
        var exists = new SqliteSelectBuilder()
            .From(link.TargetTable, TargetAlias)
            .Select(SqliteExpression.Number(1))
            .Where(SqliteWhere.Compare(
                targetKey,
                SqliteCompare.Equal,
                SqliteExpression.Column($"{TargetAlias}.{link.TargetKeyColumn}")));
        AddPredicates(exists, targetFilters);

        var main = new SqliteSelectBuilder().From(link.SourceTable, SourceAlias);
        if (prefix.Length > 0)
            main.Where(SqliteWhere.Like($"{SourceAlias}.{link.ReferenceColumn}", prefix + "%"));
        main.Where(new SqliteExistsPredicate(exists, Negated: true));
        AddPredicates(main, sourceFilters);
        return main;
    }

    public static long CountDanglingReferences(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        IEnumerable<SqlitePredicate>? sourceFilters = null,
        IEnumerable<SqlitePredicate>? targetFilters = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = BuildDanglingReferencesSelect(link, sourceFilters, targetFilters)
            .SelectCount()
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }

    public static IReadOnlyList<T> QueryDanglingReferences<T>(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? sourceFilters,
        IEnumerable<SqlitePredicate>? targetFilters,
        int? limit,
        Func<SqliteRow, T> map)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = BuildDanglingReferencesSelect(link, sourceFilters, targetFilters);
        AddSelectItems(builder, selectItems);
        if (limit.HasValue) builder.Limit(limit.Value);
        return SqliteStatementExecutor.Query(connection, builder.Build(), map);
    }

    public static void ForEachDanglingReference(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? sourceFilters,
        IEnumerable<SqlitePredicate>? targetFilters,
        int? limit,
        Action<SqliteRow> visit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(visit);
        var builder = BuildDanglingReferencesSelect(link, sourceFilters, targetFilters);
        AddSelectItems(builder, selectItems);
        if (limit.HasValue) builder.Limit(limit.Value);
        ExecuteEach(connection, builder.Build(), visit);
    }

    public static SqliteSelectBuilder BuildStatusMismatchSelect(
        SqliteReferenceLink link,
        string sourceStatusColumn,
        string targetStatusColumn,
        string sourceStatusFallback = "",
        string targetStatusFallback = "",
        IEnumerable<SqlitePredicate>? sourceFilters = null,
        IEnumerable<SqlitePredicate>? targetFilters = null)
    {
        ValidateLink(link);
        SqliteIdentifier.Require(sourceStatusColumn, nameof(sourceStatusColumn));
        SqliteIdentifier.Require(targetStatusColumn, nameof(targetStatusColumn));
        var builder = new SqliteSelectBuilder()
            .From(link.SourceTable, SourceAlias)
            .InnerJoin(
                link.TargetTable,
                TargetAlias,
                SqliteExpression.Column($"{SourceAlias}.{link.ReferenceColumn}"),
                SqliteCompare.Equal,
                BuildTargetReferenceExpression(link));
        var sourceStatus = SqliteExpression.Coalesce(
            SqliteExpression.Column($"{SourceAlias}.{sourceStatusColumn}"),
            SqliteExpression.Text(sourceStatusFallback));
        var targetStatus = SqliteExpression.Coalesce(
            SqliteExpression.Column($"{TargetAlias}.{targetStatusColumn}"),
            SqliteExpression.Text(targetStatusFallback));
        builder.Where(SqliteWhere.Compare(sourceStatus, SqliteCompare.NotEqual, targetStatus));
        AddPredicates(builder, sourceFilters);
        AddPredicates(builder, targetFilters);
        return builder;
    }

    public static long CountStatusMismatches(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        string sourceStatusColumn,
        string targetStatusColumn,
        string sourceStatusFallback = "",
        string targetStatusFallback = "",
        IEnumerable<SqlitePredicate>? sourceFilters = null,
        IEnumerable<SqlitePredicate>? targetFilters = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = BuildStatusMismatchSelect(
                link, sourceStatusColumn, targetStatusColumn,
                sourceStatusFallback, targetStatusFallback, sourceFilters, targetFilters)
            .SelectCount()
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }

    public static IReadOnlyList<T> QueryStatusMismatches<T>(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        string sourceStatusColumn,
        string targetStatusColumn,
        IEnumerable<SqliteSelectItem> selectItems,
        string sourceStatusFallback = "",
        string targetStatusFallback = "",
        IEnumerable<SqlitePredicate>? sourceFilters = null,
        IEnumerable<SqlitePredicate>? targetFilters = null,
        int? limit = null,
        Func<SqliteRow, T>? map = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(map);
        var builder = BuildStatusMismatchSelect(
            link, sourceStatusColumn, targetStatusColumn,
            sourceStatusFallback, targetStatusFallback, sourceFilters, targetFilters);
        AddSelectItems(builder, selectItems);
        if (limit.HasValue) builder.Limit(limit.Value);
        return SqliteStatementExecutor.Query(connection, builder.Build(), map);
    }

    public static void ForEachStatusMismatch(
        SQLiteConnection connection,
        SqliteReferenceLink link,
        string sourceStatusColumn,
        string targetStatusColumn,
        IEnumerable<SqliteSelectItem> selectItems,
        string sourceStatusFallback,
        string targetStatusFallback,
        IEnumerable<SqlitePredicate>? sourceFilters,
        IEnumerable<SqlitePredicate>? targetFilters,
        int? limit,
        Action<SqliteRow> visit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(visit);
        var builder = BuildStatusMismatchSelect(
            link, sourceStatusColumn, targetStatusColumn,
            sourceStatusFallback, targetStatusFallback, sourceFilters, targetFilters);
        AddSelectItems(builder, selectItems);
        if (limit.HasValue) builder.Limit(limit.Value);
        ExecuteEach(connection, builder.Build(), visit);
    }

    public static SqliteSelectBuilder BuildDuplicateGroupSelect(
        string table,
        IEnumerable<SqliteExpression> groupKeys,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? filters = null,
        long minGroupSize = 2)
    {
        SqliteIdentifier.Require(table, nameof(table));
        ArgumentNullException.ThrowIfNull(groupKeys);
        ArgumentNullException.ThrowIfNull(selectItems);
        if (minGroupSize < 2) throw new ArgumentOutOfRangeException(nameof(minGroupSize));
        var builder = new SqliteSelectBuilder().From(table);
        var keyCount = 0;
        foreach (var key in groupKeys)
        {
            ArgumentNullException.ThrowIfNull(key);
            builder.GroupBy(key);
            keyCount++;
        }
        if (keyCount == 0) throw new ArgumentException("重复键分组至少需要一个键表达式", nameof(groupKeys));
        AddSelectItems(builder, selectItems);
        AddPredicates(builder, filters);
        builder.Having(SqliteExpression.AggregateCount(), SqliteCompare.GreaterThanOrEqual, minGroupSize);
        return builder;
    }

    public static long CountDuplicateGroups(
        SQLiteConnection connection,
        string table,
        IEnumerable<SqliteExpression> groupKeys,
        IEnumerable<SqlitePredicate>? filters = null,
        long minGroupSize = 2)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var inner = BuildDuplicateGroupSelect(
            table, groupKeys, new[] { SqliteSelectItem.Count("cnt") }, filters, minGroupSize);
        var statement = new SqliteSelectBuilder()
            .FromSubquery(inner, "g")
            .SelectCount()
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }

    public static long CountDuplicateExcess(
        SQLiteConnection connection,
        string table,
        IEnumerable<SqliteExpression> groupKeys,
        IEnumerable<SqlitePredicate>? filters = null,
        long minGroupSize = 2)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var inner = BuildDuplicateGroupSelect(
            table, groupKeys, new[] { SqliteSelectItem.Count("cnt") }, filters, minGroupSize);
        var excess = SqliteExpression.Add(
            SqliteExpression.Column("g.cnt"),
            SqliteExpression.Number(-1));
        var statement = new SqliteSelectBuilder()
            .FromSubquery(inner, "g")
            .Select(SqliteSelectItem.Sum(excess, "excess", coalesceZero: true))
            .Build();
        return SqliteStatementExecutor.ScalarLong(connection, statement);
    }

    public static IReadOnlyList<T> QueryDuplicateGroups<T>(
        SQLiteConnection connection,
        string table,
        IEnumerable<SqliteExpression> groupKeys,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? filters,
        long minGroupSize,
        int? limit,
        Func<SqliteRow, T> map)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(map);
        var builder = BuildDuplicateGroupSelect(table, groupKeys, selectItems, filters, minGroupSize);
        if (limit.HasValue) builder.Limit(limit.Value);
        return SqliteStatementExecutor.Query(connection, builder.Build(), map);
    }

    public static void ForEachDuplicateGroup(
        SQLiteConnection connection,
        string table,
        IEnumerable<SqliteExpression> groupKeys,
        IEnumerable<SqliteSelectItem> selectItems,
        IEnumerable<SqlitePredicate>? filters,
        long minGroupSize,
        int? limit,
        Action<SqliteRow> visit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(visit);
        var builder = BuildDuplicateGroupSelect(table, groupKeys, selectItems, filters, minGroupSize);
        if (limit.HasValue) builder.Limit(limit.Value);
        ExecuteEach(connection, builder.Build(), visit);
    }

    private static void ExecuteEach(SQLiteConnection connection, SqliteStatement statement, Action<SqliteRow> visit)
        => SqliteStatementExecutor.Query(connection, statement, row =>
        {
            visit(row);
            return 0;
        });

    private static SqlitePredicate BuildLinkPredicate(SqliteReferenceLink link)
        => SqliteWhere.Compare(
            SqliteExpression.Column($"{SourceAlias}.{link.ReferenceColumn}"),
            SqliteCompare.Equal,
            BuildTargetReferenceExpression(link));

    private static SqliteExpression BuildTargetReferenceExpression(SqliteReferenceLink link)
    {
        var prefix = link.ReferencePrefix ?? string.Empty;
        var targetKey = SqliteExpression.Column($"{TargetAlias}.{link.TargetKeyColumn}");
        return prefix.Length == 0
            ? targetKey
            : SqliteExpression.Concat(SqliteExpression.Text(prefix), targetKey);
    }

    private static void ValidateLink(SqliteReferenceLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        SqliteIdentifier.Require(link.SourceTable, nameof(link.SourceTable));
        SqliteIdentifier.Require(link.SourceKeyColumn, nameof(link.SourceKeyColumn));
        SqliteIdentifier.Require(link.ReferenceColumn, nameof(link.ReferenceColumn));
        SqliteIdentifier.Require(link.TargetTable, nameof(link.TargetTable));
        SqliteIdentifier.Require(link.TargetKeyColumn, nameof(link.TargetKeyColumn));
    }

    private static void AddSelectItems(SqliteSelectBuilder builder, IEnumerable<SqliteSelectItem> selectItems)
    {
        ArgumentNullException.ThrowIfNull(selectItems);
        var added = 0;
        foreach (var item in selectItems)
        {
            ArgumentNullException.ThrowIfNull(item);
            builder.Select(item);
            added++;
        }
        if (added == 0) throw new ArgumentException("查询至少需要一个投影项", nameof(selectItems));
    }

    private static void AddPredicates(SqliteSelectBuilder builder, IEnumerable<SqlitePredicate>? predicates)
    {
        if (predicates is null) return;
        foreach (var predicate in predicates)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            builder.Where(predicate);
        }
    }
}
