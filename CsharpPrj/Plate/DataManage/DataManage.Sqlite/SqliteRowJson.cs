using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>SQLite 行字典的 JSON 载荷辅助：行转 JSON 对象、UTF-8 字节数与列长度表达式。</summary>
public static class SqliteRowJson
{
    public static JsonObject ToObject(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var obj = new JsonObject();
        foreach (var pair in row)
        {
            object? value = pair.Value;
            obj[pair.Key] = value switch
            {
                null => null,
                string text => JsonValue.Create(text),
                long number => JsonValue.Create(number),
                int number => JsonValue.Create(number),
                double number => JsonValue.Create(number),
                bool flag => JsonValue.Create(flag),
                byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
                _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
            };
        }
        return obj;
    }

    public static string Serialize(JsonObject obj) => obj.ToJsonString();

    public static long Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    public static SqliteExpression SizeExpression(IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var parts = columns
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Select(static c => SqliteExpression.Length(SqliteExpression.CastBlob(
                SqliteExpression.Coalesce(SqliteExpression.Column(c), SqliteExpression.Text(string.Empty)))))
            .ToArray();
        return parts.Length == 0
            ? SqliteExpression.Number(0)
            : parts.Length == 1
                ? parts[0]
                : SqliteExpression.Add(parts);
    }
}
