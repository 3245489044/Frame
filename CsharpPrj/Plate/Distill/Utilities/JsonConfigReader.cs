using System;
using System.Text.Json;

namespace Plate.Distill;

/// <summary>JSON 配置读取辅助：缺失/类型不符显式抛错，数值范围由调用方给出。</summary>
public static class JsonConfigReader
{
    public static string RequiredString(JsonElement element, string name, string errorPrefix)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException(errorPrefix + ": missing " + name);
        return value.GetString()!;
    }

    public static int OptionalInt(JsonElement root, string name, int fallback, int min, int max)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var parsed))
            return fallback;
        return Math.Clamp(parsed, min, max);
    }

    public static EvaluationWindowSpec ReadWindow(JsonElement root, string propertyName, EvaluationWindowSpec fallback)
    {
        if (!root.TryGetProperty(propertyName, out var windowElement) || windowElement.ValueKind != JsonValueKind.Object)
            return fallback;
        var kind = windowElement.TryGetProperty("kind", out var kindElement) && kindElement.ValueKind == JsonValueKind.String
            ? kindElement.GetString() ?? "days"
            : "days";
        if (kind is not ("runs" or "days")) kind = "days";
        var size = windowElement.TryGetProperty("size", out var sizeElement) && sizeElement.ValueKind == JsonValueKind.Number &&
                   sizeElement.TryGetDouble(out var parsedSize) && parsedSize > 0
            ? parsedSize
            : 7d;
        var minSamples = windowElement.TryGetProperty("minSamples", out var minElement) && minElement.ValueKind == JsonValueKind.Number &&
                         minElement.TryGetInt32(out var parsedMin) && parsedMin >= 0
            ? parsedMin
            : 1;
        return new EvaluationWindowSpec(kind, size, minSamples);
    }
}
