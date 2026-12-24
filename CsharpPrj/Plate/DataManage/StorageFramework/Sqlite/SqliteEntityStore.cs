using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 连接自管理实体仓储：在 <see cref="SqliteDatabaseProfile"/> 上打开读/写连接，
/// 复用 <see cref="SqliteTableMap"/> 与 <see cref="SqliteTableRepository{T}"/> 执行 CRUD/查询。
/// </summary>
public sealed class SqliteEntityStore<T>
{
    private readonly SqliteDatabaseProfile _database;
    private readonly SqliteTableMap _map;
    private readonly SqliteRowMapper<T> _mapper;
    private readonly Func<T, IReadOnlyDictionary<string, object?>> _toValues;
    private readonly bool _initialize;

    public SqliteEntityStore(
        SqliteDatabaseProfile database,
        SqliteTableMap map,
        Func<T, IReadOnlyDictionary<string, object?>> toValues,
        Func<SqliteRow, T> read,
        bool initialize = false)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _toValues = toValues ?? throw new ArgumentNullException(nameof(toValues));
        if (read is null) throw new ArgumentNullException(nameof(read));
        _mapper = new SqliteRowMapper<T>(map, read);
        _initialize = initialize;
    }

    public SqliteDatabaseProfile Database => _database;

    public SqliteTableMap Map => _map;

    public T? FindOne(params (string Column, object? Value)[] filters)
        => Read(connection => new SqliteTableRepository<T>(connection, _map, _mapper).FindOne(filters));

    public List<T> List(SqliteListOptions options, params (string Column, object? Value)[] filters)
        => Read(connection => new SqliteTableRepository<T>(connection, _map, _mapper).List(options, filters));

    public long Count(params (string Column, object? Value)[] filters)
        => Read(connection => new SqliteTableRepository<T>(connection, _map, _mapper).Count(filters));

    public bool Exists(params (string Column, object? Value)[] filters)
        => Read(connection => new SqliteTableRepository<T>(connection, _map, _mapper).Exists(filters));

    public string? ScalarText(string column, params (string Column, object? Value)[] filters)
        => Read(connection => new SqliteTableRepository<T>(connection, _map, _mapper).ScalarText(column, filters));

    public TStats? Aggregate<TStats>(
        Action<SqliteSelectBuilder> configure,
        Func<SqliteRow, TStats> read)
        => Read(connection => new SqliteTableRepository<T>(connection, _map, _mapper).Aggregate(configure, read));

    public IReadOnlyList<TResult> Query<TResult>(
        Action<SqliteSelectBuilder> configure,
        Func<SqliteRow, TResult> read)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(read);
        return Read(connection =>
        {
            var builder = new SqliteSelectBuilder().From(_map.Table);
            configure(builder);
            return SqliteStatementExecutor.Query(connection, builder.Build(), read);
        });
    }

    public void Upsert(T record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var values = _toValues(record);
        Execute(connection => new SqliteTableRepository<T>(connection, _map, _mapper).Upsert(values));
    }

    public int UpsertMany(IEnumerable<T> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var list = records.ToList();
        if (list.Count == 0) return 0;
        return Execute(connection =>
        {
            var repository = new SqliteTableRepository<T>(connection, _map, _mapper);
            foreach (var record in list)
            {
                if (record is null) throw new ArgumentException("UpsertMany 不能包含 null 记录", nameof(records));
                repository.Upsert(_toValues(record));
            }
            return list.Count;
        });
    }

    public void Delete(params (string Column, object? Value)[] filters)
        => Execute(connection => new SqliteTableRepository<T>(connection, _map, _mapper).Delete(filters));

    public int DeleteWhere(Action<SqliteDeleteBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return Execute(connection =>
        {
            var builder = new SqliteDeleteBuilder().From(_map.Table);
            configure(builder);
            return SqliteStatementExecutor.Execute(connection, builder.Build());
        });
    }

    public TResult Execute<TResult>(Func<SQLiteConnection, TResult> body)
        => _database.ExecuteInTransaction(body, _initialize);

    public void Execute(Action<SQLiteConnection> body)
        => _database.ExecuteInTransaction(body, _initialize);

    public TResult Read<TResult>(Func<SQLiteConnection, TResult> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (_initialize) _database.EnsureInitialized();
        return _database.Read(body);
    }
}
