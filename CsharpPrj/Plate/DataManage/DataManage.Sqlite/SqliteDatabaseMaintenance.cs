using System;
using System.Data.SQLite;
using System.Globalization;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 数据库级维护原语：PRAGMA 查询、WAL checkpoint、VACUUM 与完整性检查。</summary>
public static class SqliteDatabaseMaintenance
{
    public static long ReadReclaimableBytes(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var pageSize = ScalarLong(connection, "PRAGMA page_size;");
        var freePages = ScalarLong(connection, "PRAGMA freelist_count;");
        return Math.Max(0, pageSize * freePages);
    }

    public static long ReadReclaimableBytes(string databasePath)
    {
        using var connection = SqliteConnectionFactory.Open(databasePath, new SqliteOpenOptions
        {
            ReadOnly = true,
            Pooling = false,
            EnsureDirectory = false,
        });
        return ReadReclaimableBytes(connection);
    }

    public static string IntegrityCheck(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "unknown";
    }

    public static string IntegrityCheck(string databasePath)
    {
        using var connection = SqliteConnectionFactory.Open(databasePath, new SqliteOpenOptions
        {
            ReadOnly = true,
            Pooling = false,
            EnsureDirectory = false,
        });
        return IntegrityCheck(connection);
    }

    public static void WalCheckpointTruncate(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        command.ExecuteNonQuery();
    }

    public static void Vacuum(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "VACUUM;";
        command.ExecuteNonQuery();
    }

    public static void Vacuum(string databasePath)
    {
        using var connection = SqliteConnectionFactory.Open(databasePath, new SqliteOpenOptions
        {
            ReadOnly = false,
            Pooling = false,
            EnableWal = false,
            ForeignKeys = false,
            EnsureDirectory = false,
        });
        WalCheckpointTruncate(connection);
        Vacuum(connection);
        WalCheckpointTruncate(connection);
    }

    private static long ScalarLong(SQLiteConnection connection, string pragma)
    {
        using var command = connection.CreateCommand();
        command.CommandText = pragma;
        var value = command.ExecuteScalar();
        return value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
