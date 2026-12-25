using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace UniversalWorkflowFramework.StorageFramework.Maintenance;

/// <summary>维护域扫描投影：列或表达式；别名与行映射列名保持一致。</summary>
public sealed class SqliteMaintenanceProjection
{
    private SqliteMaintenanceProjection(string name, SqliteSelectItem item)
    {
        Name = name;
        Item = item;
    }

    public string Name { get; }

    public SqliteSelectItem Item { get; }

    public static SqliteMaintenanceProjection Column(string column)
    {
        var name = SqliteIdentifier.Require(column, nameof(column));
        return new SqliteMaintenanceProjection(name, SqliteSelectItem.Column(name, name));
    }

    public static SqliteMaintenanceProjection Expression(string name, SqliteExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var alias = SqliteIdentifier.Require(name, nameof(name));
        return new SqliteMaintenanceProjection(alias, SqliteSelectItem.FromExpression(expression, alias));
    }
}

/// <summary>
/// 表级维护域执行器：按截止时间列扫描候选、按键读取整行/删除、统计热行；
/// 表/键/截止列由调用方声明，不包含任何业务表名或描述符语义。
/// </summary>
public sealed class SqliteMaintenanceTableDomain
{
    private readonly SqliteTableMap _map;
    private readonly string _keyColumn;
    private readonly string _cutoffColumn;
    private readonly IReadOnlyList<SqliteMaintenanceProjection> _projections;

    public SqliteMaintenanceTableDomain(
        SqliteTableMap map,
        string cutoffColumn,
        IEnumerable<SqliteMaintenanceProjection>? projections = null,
        bool descending = false)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        if (map.KeyColumns.Count == 0)
            throw new InvalidOperationException($"表 {map.Table} 未声明键列");
        _keyColumn = map.KeyColumns[0];
        _cutoffColumn = map.FindColumn(cutoffColumn)
                        ?? throw new InvalidOperationException($"表 {map.Table} 无截止时间列：{cutoffColumn}");
        var selected = projections?.ToArray()
                       ?? map.ReadColumns.Select(static c => SqliteMaintenanceProjection.Column(c.Name)).ToArray();
        if (selected.Length == 0)
            throw new ArgumentException("维护域扫描投影不能为空", nameof(projections));
        if (selected.Any(static p => p is null))
            throw new ArgumentException("维护域扫描投影不能为空项", nameof(projections));
        var duplicate = selected
            .GroupBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"维护域扫描投影别名重复：{duplicate.Key}", nameof(projections));
        _projections = selected;
        Descending = descending;
        ProjectionMap = SqliteRowMap.FromColumns(selected.Select(static p => p.Name));
    }

    public SqliteTableMap Map => _map;

    public string KeyColumn => _keyColumn;

    public string CutoffColumn => _cutoffColumn;

    public bool Descending { get; }

    public IReadOnlyList<SqliteMaintenanceProjection> Projections => _projections;

    public SqliteRowMap ProjectionMap { get; }

    public SqliteStatement BuildScan(DateTimeOffset cutoffUtc, int limit)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        var cutoff = cutoffUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        var builder = new SqliteSelectBuilder().From(_map.Table);
        foreach (var projection in _projections) builder.Select(projection.Item);
        builder.Where(_cutoffColumn, SqliteCompare.LessThan, cutoff)
            .OrderBy(_cutoffColumn, Descending)
            .OrderBy(_keyColumn, Descending)
            .Limit(limit);
        return builder.Build();
    }

    public IReadOnlyList<T> Scan<T>(
        SQLiteConnection connection,
        DateTimeOffset cutoffUtc,
        int limit,
        Func<SqliteRow, T> map)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(map);
        return SqliteStatementExecutor.Query(connection, BuildScan(cutoffUtc, limit), map);
    }

    /// <summary>按主键读取整行（声明列顺序），供宿主构造行快照/归档内容；无行返回 null。</summary>
    public IReadOnlyList<KeyValuePair<string, object?>>? ReadRowValues(SQLiteConnection connection, string key)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = new SqliteSelectBuilder().From(_map.Table);
        foreach (var column in _map.Columns) builder.Select(column.Name, column.Name);
        builder.WhereEquals(_keyColumn, key).Limit(1);
        var rows = SqliteStatementExecutor.QueryRows(connection, builder.Build());
        if (rows.Count == 0) return null;
        var row = rows[0];
        var values = new List<KeyValuePair<string, object?>>(_map.Columns.Count);
        foreach (var column in _map.Columns)
            values.Add(new KeyValuePair<string, object?>(
                column.Name, row.TryGetValue(column.Name, out var value) ? value : null));
        return values;
    }

    public bool DeleteRow(SQLiteConnection connection, SQLiteTransaction transaction, string key)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        var statement = new SqliteDeleteBuilder()
            .From(_map.Table)
            .WhereEquals(_keyColumn, key)
            .Build();
        return SqliteStatementExecutor.Execute(connection, statement, transaction) > 0;
    }

    public long Count(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return SqliteQueryTools.CountRows(connection, _map.Table);
    }
}
