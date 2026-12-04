using System.Collections.Generic;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>命令参数绑定的统一入口；参数键沿用 SQLite 的 <c>@name</c> 形式。</summary>
public static class SqliteCommandExtensions
{
    public static SQLiteCommand Add(this SQLiteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, SqliteValue.Db(value));
        return command;
    }

    public static SQLiteCommand AddRange(
        this SQLiteCommand command,
        IEnumerable<KeyValuePair<string, object?>>? parameters)
    {
        if (parameters is null) return command;
        foreach (var parameter in parameters)
        {
            command.Add(parameter.Key, parameter.Value);
        }

        return command;
    }
}
