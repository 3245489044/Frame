using System;
using System.Data.SQLite;
using System.IO;
using System.Threading;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 数据库访问 Profile：集中数据库路径、读/写打开选项、可选初始化回调与瞬时故障重试；
/// 不包含表名、迁移口径或业务错误码。
/// </summary>
public sealed class SqliteDatabaseProfile
{
    public SqliteDatabaseProfile(
        string databasePath,
        SqliteOpenOptions? readWriteOptions = null,
        SqliteOpenOptions? readOnlyOptions = null,
        Action<string>? initialize = null,
        int transientRetries = 0,
        int retryDelayMs = 25)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("SQLite 路径为空", nameof(databasePath));
        DatabasePath = Path.GetFullPath(databasePath);
        ReadWriteOptions = readWriteOptions ?? new SqliteOpenOptions();
        ReadOnlyOptions = readOnlyOptions ?? new SqliteOpenOptions
        {
            ReadOnly = true,
            Pooling = true,
            EnableWal = false,
            ForeignKeys = false,
            EnsureDirectory = false,
        };
        Initialize = initialize;
        TransientRetries = Math.Max(0, transientRetries);
        RetryDelayMs = Math.Max(0, retryDelayMs);
    }

    public string DatabasePath { get; }

    public SqliteOpenOptions ReadWriteOptions { get; }

    public SqliteOpenOptions ReadOnlyOptions { get; }

    public Action<string>? Initialize { get; }

    public int TransientRetries { get; }

    public int RetryDelayMs { get; }

    public bool Exists => File.Exists(DatabasePath);

    public SQLiteConnection Open(bool readOnly = false)
        => SqliteConnectionFactory.Open(DatabasePath, readOnly ? ReadOnlyOptions : ReadWriteOptions);

    public SQLiteConnection Open(SqliteOpenOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SqliteConnectionFactory.Open(DatabasePath, options);
    }

    public SQLiteConnection OpenReadOnly() => Open(true);

    public SQLiteConnection OpenWrite() => Open(false);

    public void EnsureInitialized() => Initialize?.Invoke(DatabasePath);

    public void ExecuteInTransaction(Action<SQLiteConnection> body, bool ensureInitialized = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        ExecuteInTransaction(connection =>
        {
            body(connection);
            return 0;
        }, ensureInitialized);
    }

    public T ExecuteInTransaction<T>(Func<SQLiteConnection, T> body, bool ensureInitialized = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (ensureInitialized) EnsureInitialized();
        return ExecuteWithRetry(() =>
        {
            using var connection = OpenWrite();
            T result = default!;
            SqliteTransactionRunner.RunImmediate(connection, () => result = body(connection));
            return result;
        });
    }

    public void Read(Action<SQLiteConnection> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        Read(connection =>
        {
            body(connection);
            return 0;
        });
    }

    public T Read<T>(Func<SQLiteConnection, T> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ExecuteWithRetry(() =>
        {
            using var connection = OpenReadOnly();
            return body(connection);
        });
    }

    public T ExecuteWithRetry<T>(Func<T> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return operation();
            }
            catch (Exception ex) when (attempt < TransientRetries && SqliteErrorClassifier.IsTransient(ex))
            {
                if (RetryDelayMs > 0) Thread.Sleep(RetryDelayMs);
            }
        }
        throw new InvalidOperationException("sqlite-retry-loop-unreachable");
    }
}
