using System;
using System.Data.SQLite;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>SQLite 连接、语句与事务原语：显式 BEGIN IMMEDIATE，避免 WAL 下读锁升级瞬时冲突。</summary>
public static class SqliteDatabase
{
    public static SQLiteConnection Open(string path, bool readOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return SqliteConnectionFactory.Open(path, new SqliteOpenOptions { ReadOnly = readOnly });
    }

    public static int ExecuteNonQuery(SQLiteConnection connection, string sql)
        => SqliteStatementRunner.Execute(connection, sql);

    public static object? ExecuteScalar(SQLiteConnection connection, string sql)
        => SqliteStatementRunner.Scalar(connection, sql);

    public static void InImmediateTransaction(SQLiteConnection connection, Action body)
        => SqliteTransactionRunner.RunImmediate(connection, body);
}
