using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

public sealed record SqliteAuditSample(long Count, IReadOnlyList<string> Samples);

/// <summary>通用只读审计查询执行：同一查询定义分别生成计数与样本查询。</summary>
public static class SqliteAuditQueries
{
    public static SqliteAuditSample CountAndSample(
        SQLiteConnection connection,
        Func<SqliteSelectBuilder> queryFactory,
        string idColumn,
        int maxSamples = 0)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(queryFactory);
        long count;
        try
        {
            var countBuilder = queryFactory()
                ?? throw new InvalidOperationException("审计查询工厂返回空构造器");
            count = SqliteStatementExecutor.ScalarLong(connection, countBuilder.SelectCount().Build());
        }
        catch
        {
            return new SqliteAuditSample(0L, Array.Empty<string>());
        }
        if (count <= 0 || maxSamples <= 0)
            return new SqliteAuditSample(count, Array.Empty<string>());
        try
        {
            var sampleBuilder = queryFactory()
                ?? throw new InvalidOperationException("审计查询工厂返回空构造器");
            var sampleStatement = sampleBuilder
                .Select(idColumn, "id")
                .Limit(maxSamples)
                .Build();
            var samples = SqliteStatementExecutor.Query(
                    connection,
                    sampleStatement,
                    row => row.IsNull(0) ? string.Empty : row.Text(0))
                .Where(static id => id.Length > 0)
                .ToList();
            return new SqliteAuditSample(count, samples);
        }
        catch
        {
            return new SqliteAuditSample(count, Array.Empty<string>());
        }
    }
}
