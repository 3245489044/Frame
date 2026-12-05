using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Usharp.Adapters.Agent;

/// <summary>Agent 包稳定缓存键：配置复制、Ordinal 排序去重、长度前缀编码，避免分隔符碰撞。</summary>
internal static class AgentPackCacheKey
{
    public static string[] Normalize(IEnumerable<string>? values)
        => values?
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray()
           ?? Array.Empty<string>();

    public static string Build(Type packType, IEnumerable<string> values, params string?[] scalarValues)
    {
        var ordered = values
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();
        var builder = new StringBuilder();
        Append(builder, packType.FullName);
        foreach (var scalar in scalarValues) Append(builder, scalar);
        Append(builder, ordered.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var value in ordered) Append(builder, value);
        return builder.ToString();
    }

    private static void Append(StringBuilder builder, string? value)
    {
        var text = value ?? string.Empty;
        builder.Append(text.Length).Append(':').Append(text).Append('|');
    }
}
