using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Plate.JsonMethod.Utilities;

/// <summary>
/// 通用 JSON 标量值转换（数值/字符串 → 目标类型）；空/非法安全回退，不抛异常。
/// 统一承载散落在各宿主里的 int.TryParse / ToStr 等值转换，避免重复实现。
/// </summary>
public static class JsonValueConverter
{
    /// <summary>对象 → 可空 int（null/非法 → null）。</summary>
    public static int? ToNullableInt(object? value)
    {
        if (value is null) return null;
        return value switch
        {
            int i => i,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            double d when double.IsFinite(d) => (int)d,
            decimal m when m is >= int.MinValue and <= int.MaxValue => (int)m,
            _ => int.TryParse(value.ToString(), out var parsed) ? parsed : null,
        };
    }

    /// <summary>对象 → int（null/非法 → <paramref name="fallback"/>）。</summary>
    public static int ToInt(object? value, int fallback = 0)
        => ToNullableInt(value) ?? fallback;

    /// <summary>对象 → 可空 double（null/非法 → null）。</summary>
    public static double? ToNullableDouble(object? value)
    {
        if (value is null) return null;
        return value switch
        {
            int i => i,
            long l => l,
            double d when double.IsFinite(d) => d,
            decimal m => (double)m,
            _ => double.TryParse(value.ToString(), out var parsed) ? parsed : null,
        };
    }

    /// <summary>对象 → 规范化字符串（null → null）。</summary>
    public static string? AsString(object? value)
        => value?.ToString();

    /// <summary>任意 CLR 值 → JsonNode（字典/枚举归一为 JSON 对象/数组；已为 JsonNode 时深拷贝）。</summary>
    public static JsonNode? ToNode(object? value)
    {
        if (value is null) return null;
        if (value is JsonNode node) return node.DeepClone();
        return value switch
        {
            string s => JsonValue.Create(s),
            bool b => JsonValue.Create(b),
            int i => JsonValue.Create(i),
            long l => JsonValue.Create(l),
            double d => JsonValue.Create(d),
            float f => JsonValue.Create((double)f),
            decimal m => JsonValue.Create((double)m),
            IDictionary<string, object?> dict => DictionaryToNode(dict),
            IDictionary legacy => LegacyDictionaryToNode(legacy),
            IEnumerable enumerable => EnumerableToNode(enumerable),
            _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
        };
    }

    /// <summary>任意 CLR 值 → JsonObject（非对象/null ⇒ 空对象）。</summary>
    public static JsonObject ToObject(object? value)
    {
        if (value is JsonObject obj) return obj;
        if (value is JsonNode node) return node as JsonObject ?? new JsonObject();
        if (value is IDictionary<string, object?> dict)
            return ToNode(dict) as JsonObject ?? new JsonObject();
        return new JsonObject();
    }

    private static JsonObject DictionaryToNode(IDictionary<string, object?> dict)
    {
        var obj = new JsonObject();
        foreach (var pair in dict) obj[pair.Key] = ToNode(pair.Value);
        return obj;
    }

    private static JsonObject LegacyDictionaryToNode(IDictionary dict)
    {
        var obj = new JsonObject();
        foreach (DictionaryEntry entry in dict)
            obj[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = ToNode(entry.Value);
        return obj;
    }

    private static JsonArray EnumerableToNode(IEnumerable enumerable)
    {
        var array = new JsonArray();
        foreach (var item in enumerable) array.Add(ToNode(item));
        return array;
    }
}