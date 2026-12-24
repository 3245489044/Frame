using System.Collections.Generic;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>SQL 构造与行读取统一入口：集中查询构造与按列名读取，避免散落的裸构造/序号耦合。</summary>
public static class SqliteSql
{
    public static SqliteSelectBuilder Select() => new SqliteSelectBuilder();

    public static SqliteSelectBuilder Select(string table, string? alias = null)
        => alias is null
            ? new SqliteSelectBuilder().From(table)
            : new SqliteSelectBuilder().From(table, alias);

    public static SqliteInsertBuilder UpsertConflict(this SqliteInsertBuilder builder, string[] keys, string[] updates)
        => builder.OnConflictUpdate(keys, updates);
}

/// <summary>QueryRows 字典行的按列名读取扩展：列改名时编译期可见，避免 row.Text(0) 序号漂移。</summary>
public static class SqliteRowDictionaryExtensions
{
    public static bool IsNull(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.IsNull(row, column);

    public static string Text(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.Text(row, column);

    public static string? NullableText(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.NullableText(row, column);

    public static int Int32(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.Int32(row, column);

    public static long Long(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.Long(row, column);

    public static double Double(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.Double(row, column);

    public static bool Bool(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.Bool(row, column);

    public static byte[]? Blob(this IReadOnlyDictionary<string, object?> row, string column)
        => SqliteRowReader.Blob(row, column);
}
