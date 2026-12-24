using System.Text.Json;
using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 价值判定策略配置解析：把 JSON 配置解析为 Plate.Distill 的 DistillPolicy/ValuePolicy；
/// 只做结构校验与类型映射（阈值/规则/保留窗口），不执行评分、不依赖宿主资源加载。
/// </summary>
public static class ValuePolicyConfigParser
{
    public static (DistillPolicy Policy, ValuePolicy ValuePolicy) Parse(
        string json, string invalidPrefix = "asset-value-config-invalid")
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(invalidPrefix + ": root must be object");
        if (!root.TryGetProperty("policyVersion", out var versionElement) ||
            versionElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(versionElement.GetString()))
            throw new InvalidOperationException(invalidPrefix + ": policyVersion missing");
        var policyVersion = versionElement.GetString()!;
        var direction = RequiredString(root, "direction", invalidPrefix);
        var layers = root.TryGetProperty("layers", out var layersElement) && layersElement.ValueKind == JsonValueKind.Array
            ? layersElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!).ToList()
            : new List<string>();
        if (!root.TryGetProperty("outputSchema", out var schemaElement) || schemaElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(invalidPrefix + ": outputSchema missing");
        var templateId = root.TryGetProperty("promptTemplateId", out var templateElement) &&
                         templateElement.ValueKind == JsonValueKind.String
            ? templateElement.GetString()
            : "asset-value";
        var valuePolicyVersion = root.TryGetProperty("valuePolicyVersion", out var vpv) && vpv.ValueKind == JsonValueKind.String
            ? vpv.GetString()!
            : policyVersion;
        var promoteThreshold = root.TryGetProperty("promoteThreshold", out var thresholdElement) &&
                               thresholdElement.ValueKind == JsonValueKind.Number
            ? thresholdElement.GetDouble()
            : 60d;
        if (promoteThreshold <= 1d) promoteThreshold *= 100d;
        var rules = new List<ValueRule>();
        if (root.TryGetProperty("rules", out var rulesElement) && rulesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var rule in rulesElement.EnumerateArray())
            {
                if (rule.ValueKind != JsonValueKind.Object) continue;
                var retention = rule.TryGetProperty("retention", out var retentionElement) &&
                                retentionElement.ValueKind == JsonValueKind.Object
                    ? new RetentionWindow(
                        OptionalInt(retentionElement, "days"),
                        OptionalInt(retentionElement, "maxCount"),
                        OptionalInt(retentionElement, "rounds"))
                    : new RetentionWindow();
                rules.Add(new ValueRule(
                    RequiredString(rule, "kind", invalidPrefix),
                    RequiredEnum<ValueTier>(rule, "minTier", invalidPrefix),
                    OptionalBool(rule, "deterministicProduct"),
                    OptionalDouble(rule, "weight", 1.0),
                    OptionalBool(rule, "requireSourceDigest"),
                    OptionalBool(rule, "requireEvidenceRefs"),
                    OptionalBool(rule, "requireVerificationWhenChanged"),
                    OptionalDouble(rule, "minConfidence", 0.6),
                    OptionalInt(rule, "minSubstantiveChars") ?? 0,
                    RequiredEnum<DecayStage>(rule, "defaultDecayStage", invalidPrefix),
                    retention));
            }
        }
        var policy = new DistillPolicy(policyVersion, direction, layers, schemaElement.GetRawText(), templateId);
        var valuePolicy = new ValuePolicy(valuePolicyVersion, rules, promoteThreshold);
        return (policy, valuePolicy);
    }

    private static string RequiredString(JsonElement element, string name, string invalidPrefix)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException(invalidPrefix + ": missing " + name);
        return value.GetString()!;
    }

    private static T RequiredEnum<T>(JsonElement element, string name, string invalidPrefix) where T : struct, Enum
    {
        var text = RequiredString(element, name, invalidPrefix);
        if (!Enum.TryParse<T>(text, ignoreCase: true, out var value) || !Enum.IsDefined(typeof(T), value))
            throw new InvalidOperationException($"{invalidPrefix}: {name}={text}");
        return value;
    }

    private static bool OptionalBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static double OptionalDouble(JsonElement element, string name, double fallback)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
           value.TryGetDouble(out var number) ? number : fallback;

    private static int? OptionalInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
           value.TryGetInt32(out var number) ? number : null;
}
