using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>
/// 维护策略 profile：全局默认策略 + 按域覆盖策略；可由仓库内 JSON 文件加载，或在命令面内联传入。
/// 只承载策略数据，不执行业务逻辑；策略摘要由 MaintenanceRunOptions.ComputePolicyDigest 计算。
/// </summary>
public sealed record MaintenancePolicyProfile(
    string Name,
    MaintenanceRetentionPolicy GlobalPolicy,
    IReadOnlyDictionary<string, MaintenanceRetentionPolicy>? DomainPolicies = null)
{
    public static MaintenancePolicyProfile Parse(string json, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("maintenance-policy-profile-empty");
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("maintenance-policy-profile-invalid-json:" + ex.Message, ex);
        }
        if (node is not JsonObject root)
            throw new InvalidOperationException("maintenance-policy-profile-root-object-required");

        var profileName = NullIfBlank(ReadString(root["name"])) ?? NullIfBlank(name) ?? "custom";
        var globalNode = root["policy"] as JsonObject ?? root["globalPolicy"] as JsonObject ?? new JsonObject();
        var global = ParsePolicy(globalNode, fallback: null);

        var domains = new Dictionary<string, MaintenanceRetentionPolicy>(StringComparer.Ordinal);
        if (root["domains"] is JsonObject domainObject)
        {
            foreach (var pair in domainObject)
            {
                var domainId = pair.Key?.Trim();
                if (string.IsNullOrWhiteSpace(domainId))
                    throw new InvalidOperationException("maintenance-policy-profile-domain-key-empty");
                if (pair.Value is not JsonObject domainNode)
                    throw new InvalidOperationException("maintenance-policy-profile-domain-object-required:" + domainId);
                domains[domainId] = ParsePolicy(domainNode, global);
            }
        }
        else if (root["domains"] is not null)
        {
            throw new InvalidOperationException("maintenance-policy-profile-domains-object-required");
        }

        return new MaintenancePolicyProfile(
            profileName,
            global,
            domains.Count == 0 ? null : domains);
    }

    public static MaintenanceRetentionPolicy ParsePolicyObject(JsonObject node, MaintenanceRetentionPolicy? fallback = null)
        => ParsePolicy(node, fallback);

    public static MaintenanceRetentionPolicy ParsePolicy(JsonObject node, MaintenanceRetentionPolicy? fallback)
    {
        var basePolicy = fallback ?? new MaintenanceRetentionPolicy();
        DateTimeOffset? beforeUtc = basePolicy.BeforeUtc;
        if (node["beforeUtc"] is { } beforeNode)
        {
            var beforeText = ReadString(beforeNode);
            if (!string.IsNullOrWhiteSpace(beforeText))
            {
                if (!DateTimeOffset.TryParse(beforeText, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var parsed))
                    throw new InvalidOperationException("maintenance-policy-profile-invalid-beforeUtc:" + beforeText);
                beforeUtc = parsed.ToUniversalTime();
            }
        }

        var retentionDays = ReadInt(node["retentionDays"]) ?? basePolicy.RetentionDays;
        var keepLatest = ReadInt(node["keepLatestPerKey"]) ?? ReadInt(node["keepLatest"]) ?? basePolicy.KeepLatestPerKey;
        var tables = ReadStringArray(node["tableScopes"] ?? node["tables"]) ?? basePolicy.TableScopes;
        var archiveRequired = ReadBool(node["archiveRequired"]) ?? basePolicy.ArchiveRequired;
        var allowUnarchived = ReadBool(node["allowUnarchived"]) ?? basePolicy.AllowUnarchived;

        Dictionary<string, string>? options = null;
        if (basePolicy.Options is { Count: > 0 })
            options = new Dictionary<string, string>(basePolicy.Options, StringComparer.Ordinal);
        if (node["options"] is JsonObject optionNode)
        {
            options ??= new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in optionNode)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                var value = ReadScalarString(pair.Value);
                if (value is null) continue;
                options[pair.Key.Trim()] = value;
            }
        }

        return new MaintenanceRetentionPolicy
        {
            BeforeUtc = beforeUtc,
            RetentionDays = retentionDays,
            KeepLatestPerKey = keepLatest,
            TableScopes = tables,
            ArchiveRequired = archiveRequired,
            AllowUnarchived = allowUnarchived,
            Options = options is { Count: > 0 } ? options : null,
        };
    }

    public static MaintenanceRetentionPolicy ComposeGlobal(
        MaintenanceRetentionPolicy? profileGlobal,
        DateTimeOffset? explicitBeforeUtc,
        int? explicitRetentionDays,
        int? explicitKeepLatest,
        IReadOnlyList<string>? explicitTables,
        bool? explicitArchiveRequired,
        bool? explicitAllowUnarchived,
        IReadOnlyDictionary<string, string>? explicitOptions)
    {
        var basePolicy = profileGlobal ?? new MaintenanceRetentionPolicy();
        Dictionary<string, string>? options = null;
        if (basePolicy.Options is { Count: > 0 })
            options = new Dictionary<string, string>(basePolicy.Options, StringComparer.Ordinal);
        if (explicitOptions is { Count: > 0 })
        {
            options ??= new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in explicitOptions) options[pair.Key] = pair.Value;
        }
        return new MaintenanceRetentionPolicy
        {
            BeforeUtc = explicitBeforeUtc ?? basePolicy.BeforeUtc,
            RetentionDays = explicitRetentionDays ?? basePolicy.RetentionDays,
            KeepLatestPerKey = explicitKeepLatest ?? basePolicy.KeepLatestPerKey,
            TableScopes = explicitTables ?? basePolicy.TableScopes,
            ArchiveRequired = explicitArchiveRequired ?? basePolicy.ArchiveRequired,
            AllowUnarchived = explicitAllowUnarchived ?? basePolicy.AllowUnarchived,
            Options = options is { Count: > 0 } ? options : null,
        };
    }

    private static string? ReadScalarString(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            if (value.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
            if (value.TryGetValue<int>(out var number)) return number.ToString(CultureInfo.InvariantCulture);
            if (value.TryGetValue<long>(out var longNumber)) return longNumber.ToString(CultureInfo.InvariantCulture);
            if (value.TryGetValue<double>(out var real)) return real.ToString(CultureInfo.InvariantCulture);
        }
        return node.ToJsonString();
    }

    private static string? ReadString(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? ReadInt(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var intValue)) return intValue;
        if (value.TryGetValue<long>(out var longValue)) return (int)longValue;
        if (value.TryGetValue<string>(out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static bool? ReadBool(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<bool>(out var boolValue)) return boolValue;
        if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed)) return parsed;
        return null;
    }

    private static IReadOnlyList<string>? ReadStringArray(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            var list = new List<string>();
            foreach (var item in array)
            {
                var text = ReadString(item);
                if (!string.IsNullOrWhiteSpace(text)) list.Add(text.Trim());
            }
            return list.Count == 0 ? null : list;
        }
        var single = ReadString(node);
        if (string.IsNullOrWhiteSpace(single)) return null;
        var split = single.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return split.Length == 0 ? null : split;
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
