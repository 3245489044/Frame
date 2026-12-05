using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Share.JsonPayload;

namespace Usharp.Bundle;

/// <summary>
/// 键空间事实规范化（A2）：把「声明编译产物」与「已生成 JSON」收敛成同一字形，
/// 供门禁做纯文本 Ordinal 对拍，PowerShell 不再解析任何键空间声明字段。
/// <para>
/// 只投影既有事实字段（id/template/businessKeyTemplate/derivedPrefixes/name/direction），
/// 不派生、不校验、不复制枚举；family 与 port 按 Ordinal 排序，derivedPrefixes 保留声明序。
/// </para>
/// </summary>
public static class KeySpaceFactsNormalizer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>严格规范化：非法 JSON / null / 非对象 / 缺 id/name / 重复 family 直接失败，绝不静默丢事实。</summary>
    public static string Normalize(string json)
    {
        if (!TryNormalize(json, out var normalized, out var error))
            throw new InvalidDataException(error);
        return normalized!;
    }

    /// <summary>受控规范化入口（CLI 使用）；失败时返回 false 与可展示原因，不抛 NullRef/Json 异常。</summary>
    public static bool TryNormalize(string? json, out string? normalized, out string error)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(json) || string.Equals(json.Trim(), "null", StringComparison.OrdinalIgnoreCase))
        {
            error = "产物不含 KeySpace（JSON 为 null/空）；请先声明 [KeySpace] 并确认主构建无错误。";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            error = $"KeySpace JSON 非法：{ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"KeySpace JSON 根必须是对象，实际为 {root.ValueKind}。";
                return false;
            }

            var families = new List<FamilyFacts>();
            var familyIds = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("families", out var familyNodes))
            {
                if (familyNodes.ValueKind != JsonValueKind.Array)
                {
                    error = "KeySpace families 必须是数组。";
                    return false;
                }

                var index = 0;
                foreach (var family in familyNodes.EnumerateArray())
                {
                    index++;
                    if (family.ValueKind != JsonValueKind.Object)
                    {
                        error = $"KeySpace families[{index}] 必须是对象。";
                        return false;
                    }

                    var id = PayloadAccessor.Str(family, "id");
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        error = $"KeySpace families[{index}] 缺少非空字符串 id。";
                        return false;
                    }

                    id = id.Trim();
                    if (!familyIds.Add(id))
                    {
                        error = $"KeySpace family id 重复：'{id}'。";
                        return false;
                    }

                    // 字段类型错误不能回退成空字符串后继续冒充完整事实。
                    if (!TryReadString(family, "template", out var template, out error)
                        || !TryReadString(family, "businessKeyTemplate", out var businessKey, out error)
                        || !TryReadStrings(family, "derivedPrefixes", out var derived, out error))
                    {
                        error = $"KeySpace family '{id}'：{error}";
                        return false;
                    }

                    families.Add(new FamilyFacts(id, template, businessKey, derived));
                }
            }

            var ports = new List<PortFacts>();
            if (root.TryGetProperty("ports", out var portNodes))
            {
                if (portNodes.ValueKind != JsonValueKind.Array)
                {
                    error = "KeySpace ports 必须是数组。";
                    return false;
                }

                var index = 0;
                foreach (var port in portNodes.EnumerateArray())
                {
                    index++;
                    if (port.ValueKind != JsonValueKind.Object)
                    {
                        error = $"KeySpace ports[{index}] 必须是对象。";
                        return false;
                    }

                    var name = PayloadAccessor.Str(port, "name");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        error = $"KeySpace ports[{index}] 缺少非空字符串 name。";
                        return false;
                    }

                    if (!TryReadString(port, "direction", out var direction, out error))
                    {
                        error = $"KeySpace port '{name}'：{error}";
                        return false;
                    }

                    // 同名端口可按 family/required 等维度存在多条合法声明；此处不做唯一性推断。
                    ports.Add(new PortFacts(name.Trim(), direction));
                }
            }

            families.Sort((left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));
            // ports 是「(name, direction) 对」的集合：同名异向必须全部保留。
            ports.Sort((left, right) =>
            {
                var byName = StringComparer.Ordinal.Compare(left.Name, right.Name);
                return byName != 0 ? byName : StringComparer.Ordinal.Compare(left.Direction, right.Direction);
            });

            // 仅去除完全相同的投影行；同名但 family/required 不同的端口在投影后同形，去重避免顺序敏感假红。
            var canonicalPorts = ports
                .GroupBy(p => p.Name + "\u0000" + p.Direction, StringComparer.Ordinal)
                .Select(g => g.First())
                .ToList();
            normalized = JsonSerializer.Serialize(new KeySpaceFacts(families, canonicalPorts), Options);
            error = string.Empty;
            return true;
        }
    }

    private static bool TryReadString(JsonElement element, string property, out string value, out string error)
    {
        value = string.Empty;
        error = string.Empty;
        if (!element.TryGetProperty(property, out var raw) || raw.ValueKind == JsonValueKind.Null)
            return true;
        if (raw.ValueKind != JsonValueKind.String)
        {
            error = $"{property} 必须是字符串，实际为 {raw.ValueKind}。";
            return false;
        }

        value = raw.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryReadStrings(
        JsonElement element, string property, out IReadOnlyList<string> values, out string error)
    {
        values = Array.Empty<string>();
        error = string.Empty;
        if (!element.TryGetProperty(property, out var raw) || raw.ValueKind == JsonValueKind.Null)
            return true;
        if (raw.ValueKind != JsonValueKind.Array)
        {
            error = $"{property} 必须是字符串数组，实际为 {raw.ValueKind}。";
            return false;
        }

        var result = new List<string>();
        var index = 0;
        foreach (var item in raw.EnumerateArray())
        {
            index++;
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"{property}[{index}] 必须是字符串，实际为 {item.ValueKind}。";
                return false;
            }

            var value = item.GetString();
            if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
        }

        values = result;
        return true;
    }

    private sealed record FamilyFacts(string Id, string Template, string BusinessKeyTemplate, IReadOnlyList<string> DerivedPrefixes);

    private sealed record PortFacts(string Name, string Direction);

    private sealed record KeySpaceFacts(IReadOnlyList<FamilyFacts> Families, IReadOnlyList<PortFacts> Ports);
}
