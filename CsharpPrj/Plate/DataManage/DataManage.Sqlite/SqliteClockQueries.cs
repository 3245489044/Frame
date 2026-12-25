using System;
using System.Globalization;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 数据库时钟查询：统一通过命令执行端口读取库内 UTC 时间，避免调用方散落时间 SQL。</summary>
public static class SqliteClockQueries
{
    public const string UtcNowSql = "SELECT strftime('%Y-%m-%dT%H:%M:%fZ','now');";

    public static DateTimeOffset ReadUtcNow(IDbCommandExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);
        var value = executor.ExecuteScalar(UtcNowSql);
        return value is string text
            ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
            : throw new InvalidOperationException("数据库未返回 UTC 当前时间。");
    }
}
