using System;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 显式事务原语：BEGIN IMMEDIATE 避免 WAL 下读锁升级为写锁的瞬时冲突。</summary>
public static class SqliteTransactionRunner
{
    public static void RunImmediate(SQLiteConnection connection, Action body)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(body);
        ExecuteRaw(connection, "BEGIN IMMEDIATE;");
        try
        {
            body();
            ExecuteRaw(connection, "COMMIT;");
        }
        catch
        {
            try { ExecuteRaw(connection, "ROLLBACK;"); } catch { }
            throw;
        }
    }

    private static void ExecuteRaw(SQLiteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
