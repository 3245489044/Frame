using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Modules.Frameworks.ToolCommand;

/// <summary>参数解析/校验失败（受控码；由宿主映射为无效请求出口，禁静默降级）。</summary>
public sealed class CommandArgumentException : Exception
{
    public CommandArgumentException(string code, string message) : base(message) => Code = code;

    public string Code { get; }

    public static CommandArgumentException Invalid(string message) => new("invalid_request", message);
}

/// <summary>
/// 参数取值规范化唯一实现：列表参数支持 JSON 数组、JSON 数组字符串、CSV 与分号分隔；
/// 空段（A,,B）拒绝；JSON <c>null</c> 与空数组 <c>[]</c> 严格区分（null=缺失，[]=计数 0）。
/// </summary>
public static class ArgumentValues
{
    public static string? GetString(JsonElement? value)
    {
        if (value is null)
            return null;
        return value.Value.ValueKind switch
        {
            JsonValueKind.String => value.Value.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.Value.GetRawText(),
        };
    }

    public static int? GetInt(JsonElement? value)
    {
        if (value is null)
            return null;
        var element = value.Value;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
            return number;
        if (element.ValueKind == JsonValueKind.String &&
            int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
        {
            return number;
        }
        return null;
    }

    public static bool? GetBool(JsonElement? value)
    {
        if (value is null)
            return null;
        var element = value.Value;
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(element.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }

    public static IReadOnlyList<string>? GetStringList(
        JsonElement? value,
        bool splitDelimited = true,
        bool rejectEmptySegments = true)
    {
        if (value is null)
            return null;
        if (value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        return ReadStringList(value.Value, splitDelimited, rejectEmptySegments);
    }

    public static string? FindFirstNotEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement value, bool splitDelimited, bool rejectEmptySegments)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
            {
                var list = new List<string>();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    {
                        if (rejectEmptySegments)
                            throw CommandArgumentException.Invalid("数组参数含空元素。");
                        continue;
                    }

                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var text = item.GetString() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            if (rejectEmptySegments)
                                throw CommandArgumentException.Invalid("数组参数含空字符串元素。");
                            continue;
                        }
                        list.Add(text.Trim());
                    }
                    else
                    {
                        list.Add(item.GetRawText());
                    }
                }
                return list;
            }
            case JsonValueKind.String:
            {
                var raw = value.GetString() ?? string.Empty;
                var trimmed = raw.Trim();
                if (trimmed.Length == 0)
                    return Array.Empty<string>();

                if (trimmed.StartsWith("[", StringComparison.Ordinal))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(trimmed);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                            return ReadStringList(doc.RootElement.Clone(), splitDelimited, rejectEmptySegments);
                    }
                    catch (JsonException)
                    {
                        // 非合法 JSON 数组文本按普通字符串处理（后续校验可见失败）。
                    }
                }

                if (!splitDelimited)
                    return new[] { raw };

                var parts = trimmed.Split(new[] { ',', ';' });
                var result = new List<string>(parts.Length);
                foreach (var part in parts)
                {
                    var token = part.Trim();
                    if (token.Length == 0)
                    {
                        if (rejectEmptySegments)
                            throw CommandArgumentException.Invalid($"列表参数含空段：{raw}");
                        continue;
                    }
                    result.Add(token);
                }
                return result;
            }
            default:
                throw CommandArgumentException.Invalid($"列表参数类型不支持：{value.ValueKind}");
        }
    }
}
