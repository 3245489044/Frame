using System.Globalization;
using System.Text.Json.Nodes;

namespace Plate.JsonMethod.Utilities;

/// <summary>
/// JSON 值读取唯一实现：属性大小写不敏感查找、标量读取、字符串列表与帧列表投影。
/// 纯函数、零 IO；canonical bool 文本为小写 <c>true/false</c>，PS 兼容文本由 <see cref="PsString"/> 提供。
/// </summary>
public static class JsonValueReader
{
    public static JsonNode? Property(JsonObject? obj, string name)
        => JsonDateNormalizer.Property(obj, name);

    public static string? String(JsonObject? obj, string name, string? defaultValue = null)
    {
        var node = Property(obj, name);
        if (node is null) return defaultValue;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            if (value.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
            if (value.TryGetValue<long>(out var l)) return l.ToString(CultureInfo.InvariantCulture);
            if (value.TryGetValue<int>(out var i)) return i.ToString(CultureInfo.InvariantCulture);
            if (value.TryGetValue<double>(out var d)) return d.ToString(CultureInfo.InvariantCulture);
            return value.ToJsonString();
        }
        return node.ToJsonString();
    }

    public static string? PsString(JsonObject? obj, string name, string? defaultValue = null)
    {
        var node = Property(obj, name);
        if (node is null) return defaultValue;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            if (value.TryGetValue<bool>(out var flag)) return flag ? "True" : "False";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        return node.ToJsonString();
    }

    public static int Int(JsonObject? obj, string name, int defaultValue = 0)
    {
        var node = Property(obj, name);
        if (node is null) return defaultValue;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<long>(out var l)) return (int)l;
            if (value.TryGetValue<double>(out var d)) return (int)d;
            if (value.TryGetValue<string>(out var text) &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return defaultValue;
    }

    public static int IntFromValue(JsonNode? node)
    {
        if (node is null) return 0;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<long>(out var l)) return (int)l;
            if (value.TryGetValue<double>(out var d)) return (int)d;
            if (value.TryGetValue<string>(out var text) &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return 0;
    }

    public static int IntFromObject(JsonObject? obj, string name)
        => IntFromValue(Property(obj, name));

    public static int? IntOrNull(JsonObject? obj, string name)
        => IntOrNull(Property(obj, name));

    public static int? IntOrNull(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<long>(out var l)) return (int)l;
            if (value.TryGetValue<double>(out var d)) return (int)d;
            if (value.TryGetValue<string>(out var text) &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    public static long? LongOrNull(JsonObject? obj, string name)
        => LongOrNull(Property(obj, name));

    public static long? LongOrNull(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<long>(out var l)) return l;
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<double>(out var d)) return (long)d;
            if (value.TryGetValue<string>(out var text) &&
                long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    public static double? Double(JsonObject? obj, string name)
        => Double(Property(obj, name));

    public static double? Double(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<double>(out var d)) return d;
            if (value.TryGetValue<long>(out var l)) return l;
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<string>(out var text) &&
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    public static bool Bool(JsonObject? obj, string name, bool defaultValue = false)
    {
        var value = BoolOrNull(obj, name);
        return value ?? defaultValue;
    }

    public static bool? BoolOrNull(JsonObject? obj, string name)
        => BoolOrNull(Property(obj, name));

    public static bool? BoolOrNull(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag)) return flag;
            if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed)) return parsed;
            if (value.TryGetValue<long>(out var l)) return l != 0;
            if (value.TryGetValue<int>(out var i)) return i != 0;
        }
        return null;
    }

    /// <summary>PS 兼容文本（节点级）：字符串原样、bool 为 True/False、数值为 invariant 文本；容器按需 JSON 化。</summary>
    public static string PsString(JsonNode? node, bool serializeContainers = false)
    {
        if (node is null) return string.Empty;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            if (value.TryGetValue<bool>(out var flag)) return flag ? "True" : "False";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        return serializeContainers ? node.ToJsonString() : string.Empty;
    }

    public static JsonObject? Object(JsonObject? obj, string name)
        => Property(obj, name) as JsonObject;

    public static JsonArray? Array(JsonObject? obj, string name)
        => Property(obj, name) as JsonArray;

    public static List<JsonObject> Frames(JsonNode? framesNode)
    {
        var frames = new List<JsonObject>();
        if (framesNode is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is JsonObject frame) frames.Add(frame);
            }
        }
        else if (framesNode is JsonObject single)
        {
            frames.Add(single);
        }
        return frames;
    }

    public static List<string> StringList(JsonNode? node)
    {
        var values = new List<string>();
        if (node is JsonArray array)
        {
            foreach (var item in array)
                values.Add(ValueText(item));
        }
        else if (node is not null)
        {
            values.Add(ValueText(node));
        }
        return values;
    }

    public static string ValueText(JsonNode? node)
    {
        if (node is null) return string.Empty;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            return value.ToJsonString();
        }
        return node.ToJsonString();
    }
}
