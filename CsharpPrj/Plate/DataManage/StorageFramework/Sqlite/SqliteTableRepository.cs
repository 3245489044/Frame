using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 通用表仓储：只组装既有 Sqlite*Builder / SqliteStatementExecutor，不拥有连接生命周期（兼容事务内写）。
/// 不变量：Upsert 键集合必须等于 Map 声明列集合；过滤/排序列必须存在于 Map。
/// </summary>
public sealed class SqliteTableRepository<T>
{
    private readonly SQLiteConnection _connection;
    private readonly SqliteTableMap _map;
    private readonly SqliteRowMapper<T> _mapper;

    public SqliteTableRepository(SQLiteConnection connection, SqliteTableMap map, SqliteRowMapper<T> mapper)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(mapper);
        _connection = connection;
        _map = map;
        _mapper = mapper;
    }

    public void Upsert(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var columns = _map.Columns.Select(c => c.Name).ToList();
        var provided = new HashSet<string>(values.Keys, StringComparer.OrdinalIgnoreCase);
        if (!provided.SetEquals(columns))
        {
            var missing = columns.Where(c => !provided.Contains(c)).ToList();
            var extra = values.Keys.Where(k => _map.FindColumn(k) is null).ToList();
            throw new InvalidOperationException(
                $"Upsert 键集合与表 {_map.Table} 列声明不符：缺列 [{string.Join(",", missing)}]，多余 [{string.Join(",", extra)}]。");
        }

        var ordered = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            var key = values.Keys.First(k => string.Equals(k, column, StringComparison.OrdinalIgnoreCase));
            ordered[column] = values[key];
        }

        var statement = new SqliteInsertBuilder()
            .Into(_map.Table)
            .Values(ordered)
            .OnConflictUpdate(_map.KeyColumns, _map.UpdateColumns())
            .Build();
        SqliteStatementExecutor.Execute(_connection, statement);
    }

    public void Upsert(T record, Func<T, IReadOnlyDictionary<string, object?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Upsert(values(record));
    }

    public T? FindOne(params (string Column, object? Value)[] filters)
    {
        var builder = new SqliteSelectBuilder().From(_map.Table);
        SelectReadColumns(builder);
        ApplyFilters(builder, filters);
        builder.Limit(1);
        var rows = SqliteStatementExecutor.Query(_connection, builder.Build(), _mapper.Read);
        return rows.Count == 0 ? default : rows[0];
    }

    public List<T> List(SqliteListOptions options, params (string Column, object? Value)[] filters)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = new SqliteSelectBuilder().From(_map.Table);
        SelectReadColumns(builder);
        ApplyFilters(builder, filters);
        if (!string.IsNullOrWhiteSpace(options.DefaultOrderColumn))
        {
            var orderColumn = RequireColumn(options.DefaultOrderColumn!);
            builder.OrderBy(orderColumn, options.Descending);
        }
        if (!string.IsNullOrWhiteSpace(options.SecondaryOrderColumn))
        {
            var secondary = RequireColumn(options.SecondaryOrderColumn!);
            builder.OrderBy(secondary, options.SecondaryDescending);
        }
        builder.Limit(options.Clamp());
        return SqliteStatementExecutor.Query(_connection, builder.Build(), _mapper.Read).ToList();
    }

    public long Count(params (string Column, object? Value)[] filters)
    {
        var builder = new SqliteSelectBuilder().From(_map.Table).SelectCount();
        ApplyFilters(builder, filters);
        return SqliteStatementExecutor.ScalarLong(_connection, builder.Build());
    }

    public bool Exists(params (string Column, object? Value)[] filters) => Count(filters) > 0;

    public string? ScalarText(string column, params (string Column, object? Value)[] filters)
    {
        var resolved = RequireColumn(column);
        var builder = new SqliteSelectBuilder().From(_map.Table).Select(resolved);
        ApplyFilters(builder, filters);
        builder.Limit(1);
        var value = SqliteStatementExecutor.Scalar(_connection, builder.Build());
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public TStats? Aggregate<TStats>(Action<SqliteSelectBuilder> configure, Func<SqliteRow, TStats> read)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(read);
        var builder = new SqliteSelectBuilder().From(_map.Table);
        configure(builder);
        var rows = SqliteStatementExecutor.Query(_connection, builder.Build(), read);
        return rows.Count == 0 ? default : rows[0];
    }

    public void Delete(params (string Column, object? Value)[] filters)
    {
        var builder = new SqliteDeleteBuilder().From(_map.Table);
        foreach (var (column, value) in filters)
        {
            var resolved = RequireColumn(column);
            RequireValue(value, column);
            builder.WhereEquals(resolved, value);
        }
        SqliteStatementExecutor.Execute(_connection, builder.Build());
    }

    private void SelectReadColumns(SqliteSelectBuilder builder)
    {
        foreach (var column in _map.ReadColumns) builder.Select(column.Name);
    }

    private void ApplyFilters(SqliteSelectBuilder builder, (string Column, object? Value)[] filters)
    {
        foreach (var (column, value) in filters)
        {
            var resolved = RequireColumn(column);
            RequireValue(value, column);
            builder.WhereEquals(resolved, value);
        }
    }

    private string RequireColumn(string column)
        => _map.FindColumn(column) ?? throw new InvalidOperationException($"表 {_map.Table} 无此列：{column}");

    private static void RequireValue(object? value, string column)
    {
        if (value is null)
            throw new ArgumentNullException(nameof(value), $"过滤值不能为 null（列 {column}）。");
    }
}
