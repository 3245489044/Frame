using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

public sealed record SqliteTableCountSpec(string Name, string Table);

public sealed record SqliteDatabaseOverview(
    bool Exists,
    int? SchemaVersion,
    long SizeBytes,
    long WalBytes,
    Dictionary<string, int> TableCounts);

/// <summary>SQLite 数据库巡检通用件：schema 版本、文件/WAL 大小、按声明表清单统计行数。</summary>
public static class SqliteDatabaseInspector
{
    public static int? ReadSchemaVersion(
        SQLiteConnection connection,
        string migrationsTable = "schema_migrations",
        string versionColumn = "version")
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(migrationsTable))
            throw new ArgumentException("迁移表名不能为空", nameof(migrationsTable));
        if (!SqliteSchemaProbe.TableExists(connection, migrationsTable)) return null;
        var statement = new SqliteSelectBuilder()
            .From(migrationsTable)
            .Select(SqliteSelectItem.Aggregate("MAX", versionColumn, "schema_version"))
            .Build();
        var value = SqliteStatementExecutor.Scalar(connection, statement);
        return value is null or DBNull ? null : (int)SqliteValue.Long(value);
    }

    public static Dictionary<string, int> CountTables(
        SQLiteConnection connection,
        IEnumerable<SqliteTableCountSpec> tables,
        bool missingAsZero = true)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tables);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var spec in tables)
        {
            if (spec is null || string.IsNullOrWhiteSpace(spec.Name) || string.IsNullOrWhiteSpace(spec.Table))
                throw new ArgumentException("表计数声明不能为空", nameof(tables));
            if (!SqliteSchemaProbe.TableExists(connection, spec.Table))
            {
                if (missingAsZero) counts[spec.Name] = 0;
                continue;
            }
            var statement = new SqliteSelectBuilder().From(spec.Table).SelectCount().Build();
            counts[spec.Name] = SqliteStatementExecutor.ScalarInt(connection, statement);
        }
        return counts;
    }

    public static SqliteDatabaseOverview ReadOverview(
        SqliteDatabaseProfile profile,
        IReadOnlyList<SqliteTableCountSpec>? tables = null,
        string migrationsTable = "schema_migrations",
        string versionColumn = "version")
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.Exists)
            return new SqliteDatabaseOverview(false, null, 0, 0, new Dictionary<string, int>(StringComparer.Ordinal));

        var size = SafeFileLength(profile.DatabasePath);
        var wal = SafeFileLength(profile.DatabasePath + "-wal");
        using var connection = profile.OpenReadOnly();
        var schemaVersion = ReadSchemaVersion(connection, migrationsTable, versionColumn);
        var counts = tables is null
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : CountTables(connection, tables);
        return new SqliteDatabaseOverview(true, schemaVersion, size, wal, counts);
    }

    private static long SafeFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }
}
