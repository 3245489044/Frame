using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

public sealed record DecisionCacheSchema(string Table, string KeyColumn, string ValueColumn);

/// <summary>内容寻址决策缓存通用实现：TryGet 读取命中并自增 hit_count，Put 按 key 幂等覆盖。</summary>
public static class SqliteKeyValueCache
{

    public static bool TryGet(string path, DecisionCacheSchema schema, string cacheKey, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(cacheKey)) return false;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            string? found;
            using (var connection = SqliteDatabase.Open(path, readOnly: true))
            {
                var statement = SqliteSql.Select()
                    .From(schema.Table)
                    .Select(schema.ValueColumn, "value")
                    .WhereEquals(schema.KeyColumn, cacheKey)
                    .Limit(1)
                    .Build();
                found = SqliteStatementRunner.Query(connection, statement,
                    row => row.IsNull(0) ? null : row.Text(0)).FirstOrDefault();
            }
            if (string.IsNullOrWhiteSpace(found)) return false;
            TouchHit(path, schema, cacheKey);
            value = found!;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool Put(
        string path,
        DecisionCacheSchema schema,
        string cacheKey,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyCollection<string> conflictColumns)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(cacheKey)) return false;
        if (values is null || values.Count == 0) return false;
        try
        {
            using var connection = SqliteDatabase.Open(path, readOnly: false);
            var builder = new SqliteInsertBuilder()
                .Into(schema.Table)
                .Value(schema.KeyColumn, cacheKey)
                .Values(values);
            if (conflictColumns is { Count: > 0 })
            {
                builder = builder.OnConflictUpdate(
                    new[] { schema.KeyColumn },
                    conflictColumns.Select(static c => new SqliteConflictUpdate(c)).ToArray());
            }
            SqliteStatementRunner.Execute(connection, builder.Build());
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void TouchHit(string path, DecisionCacheSchema schema, string cacheKey)
    {
        try
        {
            using var connection = SqliteDatabase.Open(path, readOnly: false);
            var update = new SqliteUpdateBuilder()
                .Update(schema.Table)
                .Set(SqliteAssignment.IncrementCoalesce("hit_count", 1))
                .Set(SqliteAssignment.Value("last_hit_at_utc", PlatformClock.NowIso()))
                .WhereEquals(schema.KeyColumn, cacheKey)
                .Build();
            SqliteStatementRunner.Execute(connection, update);
        }
        catch
        {
            // 命中计数失败不影响缓存读取。
        }
    }
}
