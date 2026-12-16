using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Modules.Frameworks.ToolCommand;

/// <summary>
/// JSON 文本取值辅助的唯一实现：ISO 日期字符串归一到 UTC（"o" 格式）、属性大小写不敏感查找。
/// 不在此层做 JSON 序列化/反序列化选项（由平台 JSON 门面负责）。
/// </summary>
public static class JsonDateNormalizer
{
    private static readonly Regex IsoDateRegex =
        new("^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}", RegexOptions.CultureInvariant);

    public static void Normalize(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToList())
            {
                var value = obj[key];
                if (value is JsonValue jv && jv.TryGetValue<string>(out var text) && IsoDateRegex.IsMatch(text) &&
                    DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var parsed))
                {
                    obj[key] = parsed.ToUniversalTime().ToString("o");
                    continue;
                }
                Normalize(value);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
                Normalize(item);
        }
    }

    public static JsonObject? Normalize(JsonObject? obj)
    {
        Normalize((JsonNode?)obj);
        return obj;
    }

    public static JsonNode? Property(JsonObject? obj, string name)
    {
        if (obj is null)
            return null;
        if (obj.TryGetPropertyValue(name, out var value))
            return value;
        foreach (var pair in obj)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        }
        return null;
    }
}
