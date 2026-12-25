using System;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>JSON 标量宽松读取：兼容数字/字符串表示，严格字符串读取供配置 schema 校验使用。</summary>
public static class JsonScalar
{
    public static bool TryReadInt(JsonNode? node, out int value)
    {
        value = 0;
        if (node is not JsonValue json) return false;
        var text = json.ToString();
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            value = i;
            return true;
        }
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
            && l >= int.MinValue && l <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }
        return false;
    }

    public static bool TryReadLong(JsonNode? node, out long value)
    {
        value = 0;
        return node is JsonValue json
               && long.TryParse(json.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryReadDecimal(JsonNode? node, out decimal value)
    {
        value = 0m;
        return node is JsonValue json
               && decimal.TryParse(json.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryReadBool(JsonNode? node, out bool value)
    {
        value = false;
        return node is JsonValue json && bool.TryParse(json.ToString(), out value);
    }

    public static bool TryReadStrictString(JsonNode? node, out string? value)
    {
        value = null;
        if (node is null) return true;
        if (node is JsonValue json && json.TryGetValue<string>(out var text))
        {
            value = text;
            return true;
        }
        return false;
    }

    public static string? ReadText(JsonObject? obj, string key)
    {
        if (obj is null) return null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node.ToString();
    }
}
