using System;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 瞬时故障判定单源：仅 BUSY/LOCKED/IOERR/FULL 与超时/IO 可重试。</summary>
public static class SqliteErrorClassifier
{
    public static bool IsTransient(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SQLiteException sqlite)
            {
                var primary = ((int)sqlite.ResultCode) & 0xFF;
                return primary is 5 or 6 or 10 or 13;
            }
            if (current is TimeoutException || current is System.IO.IOException) return true;
        }
        return false;
    }
}
