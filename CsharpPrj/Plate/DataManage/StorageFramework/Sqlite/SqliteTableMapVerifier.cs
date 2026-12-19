using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>表映射对账：返回差异清单（空 = 一致），供 selftest / 装配期校验。</summary>
public static class SqliteTableMapVerifier
{
    public static IReadOnlyList<string> Verify(SQLiteConnection connection, params SqliteTableMap[] maps)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var differences = new List<string>();
        foreach (var map in maps ?? Array.Empty<SqliteTableMap>())
        {
            if (map is null) continue;
            try
            {
                map.Validate(connection);
            }
            catch (Exception ex)
            {
                differences.Add($"{map.Table}: {ex.Message}");
            }
        }
        return differences;
    }
}
