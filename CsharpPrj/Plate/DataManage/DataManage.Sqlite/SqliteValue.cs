using System;
using System.Data;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 基础值转换。null 与 DBNull 按同一边界处理，不包含任何业务标识或枚举映射。</summary>
public static class SqliteValue
{
    /// <summary>把 CLR null 统一转换为驱动可接受的 <see cref="DBNull.Value"/>。</summary>
    public static object Db(object? value) => value ?? DBNull.Value;

    public static bool IsNull(object? value) => value is null or DBNull;

    /// <summary>保持 Slice 既有数值口径：空值为 0，其余使用 <see cref="Convert.ToInt64(object?)"/>。</summary>
    public static long Long(object? value)
        => IsNull(value) ? 0L : Convert.ToInt64(value);

    public static double Double(object? value)
        => IsNull(value) ? 0d : Convert.ToDouble(value);

    /// <summary>保持 Slice 既有文本口径：空值为空字符串，其余使用 <see cref="Convert.ToString(object?)"/>。</summary>
    public static string Text(object? value)
        => IsNull(value) ? string.Empty : Convert.ToString(value) ?? string.Empty;

    public static string? NullableText(object? value)
        => IsNull(value) ? null : Convert.ToString(value);

    public static byte[]? Bytes(object? value)
        => IsNull(value) ? null : value as byte[];

    /// <summary>保持既有 <c>DateTimeOffset.Parse</c> 口径；严格格式/区域改革应另行立项。</summary>
    public static DateTimeOffset DateTimeOffset(object? value)
        => System.DateTimeOffset.Parse(Text(value));
}
