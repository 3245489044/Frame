using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>按表映射派生的只读查询构造：列投影/计数/过滤统一校验列存在，不包含业务字段语义。</summary>
public sealed class SqliteRepositoryQuery
{
    private readonly SqliteTableMap _map;

    public SqliteRepositoryQuery(SqliteTableMap map)
        => _map = map ?? throw new ArgumentNullException(nameof(map));

    public SqliteTableMap Map => _map;

    public SqliteSelectBuilder Select(IEnumerable<string>? columns = null)
    {
        var builder = new SqliteSelectBuilder().From(_map.Table);
        foreach (var column in columns ?? _map.ReadColumns.Select(static c => c.Name))
            builder.Select(RequireColumn(column));
        return builder;
    }

    public SqliteSelectBuilder Count()
        => new SqliteSelectBuilder().From(_map.Table).SelectCount();

    public string RequireColumn(string column)
        => _map.FindColumn(column)
           ?? throw new InvalidOperationException($"表 {_map.Table} 无此列：{column}");

    public void ApplyFilters(SqliteSelectBuilder builder, IEnumerable<(string Column, object? Value)>? filters)
    {
        if (filters is null) return;
        foreach (var (column, value) in filters)
            builder.WhereEquals(RequireColumn(column), value);
    }

    public SqlitePredicate Filter(string column, SqliteCompare op, object? value)
    {
        var resolved = RequireColumn(column);
        return new SqliteCondition(resolved, op, value);
    }
}

/// <summary>
/// 键值文档仓储：在既有 <see cref="SqliteTableMap"/> / <see cref="SqliteWriteCommands"/> / <see cref="SqliteSelectBuilder"/>
/// 之上提供按键读取、过滤分页、插入、OR REPLACE 与 upsert；连接与事务生命周期由调用方持有。
/// </summary>
public sealed class SqliteKeyedDocumentStore<T>
{
    private readonly SQLiteConnection _connection;
    private readonly SqliteRepositoryQuery _query;
    private readonly Func<SqliteRow, T> _read;
    private readonly SQLiteTransaction? _transaction;

    public SqliteKeyedDocumentStore(
        SQLiteConnection connection,
        SqliteTableMap map,
        Func<SqliteRow, T> read,
        SQLiteTransaction? transaction = null)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _query = new SqliteRepositoryQuery(map ?? throw new ArgumentNullException(nameof(map)));
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _transaction = transaction;
    }

    public SqliteTableMap Map => _query.Map;

    public SqliteSelectBuilder SelectBuilder(IEnumerable<string>? columns = null) => _query.Select(columns);

    public SqliteSelectBuilder CountBuilder() => _query.Count();

    public IReadOnlyList<T> Query(SqliteSelectBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return SqliteStatementExecutor.Query(_connection, builder.Build(), _read, _transaction);
    }

    public T? First(SqliteSelectBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return Query(builder.Limit(1)).FirstOrDefault();
    }

    public T? FindOne(params (string Column, object? Value)[] filters)
    {
        var builder = SelectBuilder();
        _query.ApplyFilters(builder, filters);
        return First(builder);
    }

    public List<T> List(SqliteListOptions options, params (string Column, object? Value)[] filters)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = SelectBuilder();
        _query.ApplyFilters(builder, filters);
        if (!string.IsNullOrWhiteSpace(options.DefaultOrderColumn))
            builder.OrderBy(_query.RequireColumn(options.DefaultOrderColumn!), options.Descending);
        if (!string.IsNullOrWhiteSpace(options.SecondaryOrderColumn))
            builder.OrderBy(_query.RequireColumn(options.SecondaryOrderColumn!), options.SecondaryDescending);
        builder.Limit(options.Clamp());
        return Query(builder).ToList();
    }

    public List<T> List(
        Action<SqliteSelectBuilder>? configure,
        params (string Column, object? Value)[] filters)
    {
        var builder = SelectBuilder();
        _query.ApplyFilters(builder, filters);
        configure?.Invoke(builder);
        return Query(builder).ToList();
    }

    public long Count(
        Action<SqliteSelectBuilder>? configure = null,
        params (string Column, object? Value)[] filters)
    {
        var builder = CountBuilder();
        _query.ApplyFilters(builder, filters);
        configure?.Invoke(builder);
        return SqliteStatementExecutor.ScalarLong(_connection, builder.Build(), _transaction);
    }

    public string? ScalarText(string column, params (string Column, object? Value)[] filters)
    {
        var builder = SelectBuilder(new[] { column });
        _query.ApplyFilters(builder, filters);
        builder.Limit(1);
        return SqliteStatementExecutor.ScalarText(_connection, builder.Build(), _transaction);
    }

    public int Insert(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return SqliteStatementExecutor.Execute(_connection,
            SqliteWriteCommands.BuildInsert(Map.Table, values), _transaction);
    }

    public int InsertReplace(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0) throw new ArgumentException("写入列值不能为空", nameof(values));
        var builder = new SqliteInsertBuilder().Into(Map.Table).OrReplace();
        foreach (var pair in values) builder.Value(pair.Key, pair.Value);
        return SqliteStatementExecutor.Execute(_connection, builder.Build(), _transaction);
    }

    public int Upsert(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return SqliteStatementExecutor.Execute(_connection,
            SqliteWriteCommands.BuildUpsert(Map.Table, values, Map.KeyColumns, Map.UpdateColumns()), _transaction);
    }
}

/// <summary>事件/时间序列仓储模板：追加写入与按时间列排序的最近记录查询；时间列由调用方声明。</summary>
public sealed class SqliteEventLogStore<T>
{
    private readonly SQLiteConnection _connection;
    private readonly SqliteKeyedDocumentStore<T> _store;
    private readonly string _timeColumn;
    private readonly SQLiteTransaction? _transaction;

    public SqliteEventLogStore(
        SQLiteConnection connection,
        SqliteTableMap map,
        Func<SqliteRow, T> read,
        string timeColumn,
        SQLiteTransaction? transaction = null)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _transaction = transaction;
        _store = new SqliteKeyedDocumentStore<T>(connection, map, read, transaction);
        _timeColumn = _store.Map.FindColumn(timeColumn)
            ?? throw new InvalidOperationException($"表 {_store.Map.Table} 无时间列：{timeColumn}");
    }

    public SqliteKeyedDocumentStore<T> Store => _store;

    public int Append(IReadOnlyDictionary<string, object?> values, bool replace = false)
        => replace ? _store.InsertReplace(values) : _store.Insert(values);

    public IReadOnlyList<T> Recent(
        int limit,
        params (string Column, object? Value)[] filters)
        => _store.List(builder => builder
            .OrderBy(_timeColumn, descending: true)
            .Limit(limit), filters);

    public long MaxLong(string column, params (string Column, object? Value)[] filters)
    {
        var resolved = _store.Map.FindColumn(column)
            ?? throw new InvalidOperationException($"表 {_store.Map.Table} 无此列：{column}");
        var builder = new SqliteSelectBuilder()
            .From(_store.Map.Table)
            .Select(SqliteSelectItem.Aggregate("MAX", resolved, "max_value"));
        foreach (var (filterColumn, value) in filters)
        {
            var filterResolved = _store.Map.FindColumn(filterColumn)
                ?? throw new InvalidOperationException($"表 {_store.Map.Table} 无此列：{filterColumn}");
            builder.WhereEquals(filterResolved, value);
        }
        return SqliteStatementExecutor.ScalarLong(_connection, builder.Build(), _transaction);
    }
}
