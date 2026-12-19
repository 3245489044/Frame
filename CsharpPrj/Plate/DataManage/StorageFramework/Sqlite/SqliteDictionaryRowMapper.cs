using System;
using System.Collections.Generic;
using System.Globalization;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>按列名的行投影（<see cref="Dictionary{TKey, TValue}"/> 行，供 QueryRows 路径使用）。</summary>
public static class SqliteDictionaryRowMapper
{
    public static string Text(IReadOnlyDictionary<string, object?> row, string col)
        => row.TryGetValue(col, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    public static int Int32(IReadOnlyDictionary<string, object?> row, string col)
        => (int)Long(row, col);

    public static long Long(IReadOnlyDictionary<string, object?> row, string col)
        => row.TryGetValue(col, out var value) && value is not null
           && long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
               NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
}
