using System;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>
/// 在当前连接上执行 <c>BEGIN IMMEDIATE</c> 的同步嵌套原子批。
/// 仅用于连接尚未由外部原生事务管理的场景；嵌套调用内联，由最外层统一提交/回滚。
/// </summary>
public sealed class SqliteAtomicBatch
{
    private readonly SQLiteConnection _connection;
    private int _depth;

    public SqliteAtomicBatch(SQLiteConnection connection)
        => _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    public void Execute(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_depth > 0)
        {
            _depth++;
            try
            {
                action();
            }
            finally
            {
                _depth--;
            }

            return;
        }

        using (var begin = _connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            begin.ExecuteNonQuery();
        }

        _depth = 1;
        try
        {
            action();
            using var commit = _connection.CreateCommand();
            commit.CommandText = "COMMIT;";
            commit.ExecuteNonQuery();
        }
        catch
        {
            try
            {
                using var rollback = _connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                rollback.ExecuteNonQuery();
            }
            catch (Exception)
            {
                // 事务可能已被驱动或连接收尾：保留原始失败，不覆盖。
            }

            throw;
        }
        finally
        {
            _depth = 0;
        }
    }
}
