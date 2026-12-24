using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Plate.Distill;

/// <summary>JSON 节点安全读取与规范化辅助：解析失败返回 null，不做静默业务兜底。</summary>
public static class JsonNodeAccess
{
    public static string? Text(JsonNode? node)
    {
        if (node is null) return null;
        try
        {
            return node.GetValue<string>();
        }
        catch
        {
            return node.ToJsonString().Trim('"');
        }
    }

    public static double? Number(JsonNode? node)
    {
        if (node is null) return null;
        try
        {
            if (node is JsonValue value && value.TryGetValue<double>(out var number)) return number;
            return double.TryParse(node.ToJsonString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<string> StringArray(JsonNode? node)
    {
        if (node is not JsonArray array) return Array.Empty<string>();
        var values = new List<string>();
        foreach (var item in array)
        {
            var text = Text(item);
            if (!string.IsNullOrWhiteSpace(text)) values.Add(text!);
        }
        return values;
    }

    public static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    public static JsonArray AppendHistory(JsonArray? history, string status, string note, string atUtc)
    {
        var next = history is null ? new JsonArray() : (JsonArray)history.DeepClone();
        next.Add(new JsonObject
        {
            ["atUtc"] = atUtc,
            ["status"] = status,
            ["note"] = Bound(note, 240),
        });
        return next;
    }

    public static string FormatNumber(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string Bound(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? string.Empty : text[..max];
}
