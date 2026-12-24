using System;
using System.Data.SQLite;
using System.IO;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 连接打开策略（只读/读写、连接池、busy_timeout、WAL 与外键开关）。</summary>
public sealed record SqliteOpenOptions
{
    public bool ReadOnly { get; init; }
    public bool Pooling { get; init; } = true;
    public int BusyTimeoutMs { get; init; } = 5000;
    public bool EnableWal { get; init; } = true;
    public bool ForeignKeys { get; init; } = true;
    public bool EnsureDirectory { get; init; } = true;
}

/// <summary>
/// SQLite 连接打开与 PRAGMA 初始化唯一实现；不包含任何表名/领域语义。
/// 写连接默认启用 WAL、busy_timeout、外键；只读连接仅设置 busy_timeout。
/// </summary>
public static class SqliteConnectionFactory
{
    public static string BuildConnectionString(string path, bool readOnly, bool pooling = true)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("SQLite 路径为空", nameof(path));
        return new SQLiteConnectionStringBuilder
        {
            DataSource = path,
            Version = 3,
            ReadOnly = readOnly,
            Pooling = pooling,
        }.ToString();
    }

    public static string BuildReadOnlyConnectionString(string path, bool pooling = true)
        => BuildConnectionString(path, readOnly: true, pooling);

    /// <summary>按既有连接串重新打开连接（复用 DataSource/Pooling，只读与 PRAGMA 按统一策略初始化）。</summary>
    public static SQLiteConnection OpenFromConnectionString(string connectionString, bool readOnly = false)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("连接串不能为空。", nameof(connectionString));
        var builder = new SQLiteConnectionStringBuilder(connectionString);
        var options = new SqliteOpenOptions { ReadOnly = readOnly, Pooling = builder.Pooling };
        return Open(builder.DataSource, options);
    }

    public static SQLiteConnection Open(string path, SqliteOpenOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("SQLite 路径为空", nameof(path));

        var opts = options ?? new SqliteOpenOptions();
        if (!opts.ReadOnly && opts.EnsureDirectory)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);
        }

        var connectionString = new SQLiteConnectionStringBuilder
        {
            DataSource = path,
            Version = 3,
            ReadOnly = opts.ReadOnly,
            Pooling = opts.Pooling,
        }.ToString();

        var connection = new SQLiteConnection(connectionString);
        try
        {
            connection.Open();
            if (opts.ReadOnly)
            {
                if (opts.BusyTimeoutMs > 0)
                    ExecutePragma(connection, $"PRAGMA busy_timeout={opts.BusyTimeoutMs};");
            }
            else
            {
                if (opts.EnableWal)
                    ExecutePragma(connection, "PRAGMA journal_mode=WAL;");
                if (opts.BusyTimeoutMs > 0)
                    ExecutePragma(connection, $"PRAGMA busy_timeout={opts.BusyTimeoutMs};");
                if (opts.ForeignKeys)
                    ExecutePragma(connection, "PRAGMA foreign_keys=ON;");
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void ExecutePragma(SQLiteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
