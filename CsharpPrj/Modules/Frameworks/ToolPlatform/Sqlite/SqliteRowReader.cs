using System;
using System.Collections.Generic;
using System.Globalization;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// QueryRows 字典行的按列名读取唯一实现：列改名时编译期可见，避免 row.Text(0) 序号漂移。
/// <para>调用方 <c>SqliteRowDictionaryExtensions</c> 为一行转发扩展，调用方零改动；本类不定义扩展方法，避免双扩展歧义。</para>
/// </summary>
public static class SqliteRowReader
{
    public static bool IsNull(IReadOnlyDictionary<string, object?> row, string column)
        => !row.TryGetValue(column, out var value) || value is null;

    public static string Text(IReadOnlyDictionary<string, object?> row, string column)
        => row.TryGetValue(column, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    public static string? NullableText(IReadOnlyDictionary<string, object?> row, string column)
        => row.TryGetValue(column, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;

    public static int Int32(IReadOnlyDictionary<string, object?> row, string column)
        => (int)Long(row, column);

    public static long Long(IReadOnlyDictionary<string, object?> row, string column)
        => row.TryGetValue(column, out var value) && value is not null
           && long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
               NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

    public static double Double(IReadOnlyDictionary<string, object?> row, string column)
        => row.TryGetValue(column, out var value) && value is not null
           && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
               NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0d;

    public static bool Bool(IReadOnlyDictionary<string, object?> row, string column)
        => row.TryGetValue(column, out var value) && value is not null
           && (Convert.ToString(value, CultureInfo.InvariantCulture) is "1" or "-1"
               || string.Equals(Convert.ToString(value, CultureInfo.InvariantCulture), "true", StringComparison.OrdinalIgnoreCase));

    public static byte[]? Blob(IReadOnlyDictionary<string, object?> row, string column)
        => row.TryGetValue(column, out var value) ? value as byte[] : null;
}
