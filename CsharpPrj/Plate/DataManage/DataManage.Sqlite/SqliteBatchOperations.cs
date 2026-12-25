using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Threading;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>维护批处理通用件：按键删除、游标分批读取与条件删除；不包含具体表名/保留策略。</summary>
public static class SqliteBatchOperations
{
    public static int DeleteByKeys<TKey>(
        SQLiteConnection connection,
        string table,
        string keyColumn,
        IEnumerable<TKey> keys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(keys);
        var deleted = 0;
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statement = new SqliteDeleteBuilder()
                .From(table)
                .WhereEquals(keyColumn, key)
                .Build();
            deleted += SqliteStatementExecutor.Execute(connection, statement);
        }
        return deleted;
    }

    public static int DeleteByKeys<TKey>(
        SqliteDatabaseProfile profile,
        string table,
        string keyColumn,
        IEnumerable<TKey> keys,
        bool ensureInitialized = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keys);
        var materialized = keys.ToArray();
        if (materialized.Length == 0) return 0;
        return profile.ExecuteInTransaction(
            connection => DeleteByKeys(connection, table, keyColumn, materialized, cancellationToken),
            ensureInitialized);
    }

    public static int DeleteWhere(
        SQLiteConnection connection,
        string table,
        Action<SqliteDeleteBuilder> configure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(configure);
        cancellationToken.ThrowIfCancellationRequested();
        var builder = new SqliteDeleteBuilder().From(table);
        configure(builder);
        return SqliteStatementExecutor.Execute(connection, builder.Build());
    }

    public static IReadOnlyList<T> ReadCursorBatch<TKey, T>(
        SQLiteConnection connection,
        string table,
        string keyColumn,
        IEnumerable<string> selectColumns,
        TKey afterCursor,
        int take,
        Func<SqliteRow, T> map,
        Action<SqliteSelectBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(map);
        var builder = new SqliteSelectBuilder().From(table);
        builder.SelectColumns(selectColumns);
        configure?.Invoke(builder);
        builder.Where(keyColumn, SqliteCompare.GreaterThan, afterCursor);
        builder.OrderBy(keyColumn);
        builder.Limit(Math.Max(1, take));
        return SqliteStatementExecutor.Query(connection, builder.Build(), map);
    }

    public static long SumColumnBytes(SQLiteConnection connection, string table, string column)
        => SqliteQueryTools.SumColumnBytes(connection, table, column);

    public static IReadOnlyDictionary<string, byte[]> ReadBlobsByKeys(
        SQLiteConnection connection,
        string table,
        string keyColumn,
        string codecColumn,
        string dataColumn,
        IEnumerable<string> keys,
        Func<string?, byte[], byte[]> decode,
        int batchSize = 400)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(decode);
        SqliteIdentifier.Require(table, nameof(table));
        SqliteIdentifier.Require(keyColumn, nameof(keyColumn));
        SqliteIdentifier.Require(codecColumn, nameof(codecColumn));
        SqliteIdentifier.Require(dataColumn, nameof(dataColumn));
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var distinct = keys
            .Where(static key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (distinct.Length == 0) return result;

        var size = Math.Max(1, batchSize);
        for (var offset = 0; offset < distinct.Length; offset += size)
        {
            var count = Math.Min(size, distinct.Length - offset);
            var chunk = distinct.Skip(offset).Take(count).Select(static key => (object?)key).ToList();
            var builder = new SqliteSelectBuilder()
                .From(table)
                .Select(keyColumn, "k")
                .Select(codecColumn, "c")
                .Select(dataColumn, "d")
                .Where(new SqliteInCondition(SqliteExpression.Column(keyColumn), chunk));
            var statement = builder.Build();
            SqliteStatementExecutor.Query(connection, statement, row =>
            {
                var data = row.Bytes(2);
                if (data is null) return 0;
                var codec = row.NullableText(1);
                result[row.Text(0)] = decode(codec, data);
                return 1;
            });
        }
        return result;
    }
}
