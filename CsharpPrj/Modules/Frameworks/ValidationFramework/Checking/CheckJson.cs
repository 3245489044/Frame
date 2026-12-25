using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValidationFramework.Checking;

internal static class CheckJson
{
    public static JsonNode? Property(JsonObject? obj, string name)
    {
        if (obj is null) return null;
        if (obj.TryGetPropertyValue(name, out var node)) return node;
        foreach (var pair in obj)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        }
        return null;
    }

    public static string? GetString(JsonObject? obj, string name, string? defaultValue = null)
    {
        var node = Property(obj, name);
        if (node is null) return defaultValue;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            if (value.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? defaultValue;
        }
        return node.ToJsonString();
    }

    public static int GetInt(JsonObject? obj, string name, int defaultValue = 0)
    {
        var node = Property(obj, name);
        if (node is null) return defaultValue;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var number)) return number;
            if (value.TryGetValue<long>(out var longNumber)) return (int)longNumber;
            if (value.TryGetValue<double>(out var doubleNumber)) return (int)doubleNumber;
            if (value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed)) return parsed;
        }
        return defaultValue;
    }

    public static double? GetDouble(JsonObject? obj, string name)
    {
        var node = Property(obj, name);
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<double>(out var number)) return number;
            if (value.TryGetValue<int>(out var intNumber)) return intNumber;
            if (value.TryGetValue<long>(out var longNumber)) return longNumber;
            if (value.TryGetValue<decimal>(out var decimalNumber)) return (double)decimalNumber;
            if (value.TryGetValue<string>(out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    public static JsonObject? GetObject(JsonObject? obj, string name) => Property(obj, name) as JsonObject;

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
