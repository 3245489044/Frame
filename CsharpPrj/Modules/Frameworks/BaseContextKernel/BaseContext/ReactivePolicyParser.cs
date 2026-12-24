using System.Text.Json;
using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 声明式反应式策略 JSON 解析：指标条件/阈值/参数规则通用解析，错误码前缀由调用方注入。
/// 业务动作名与指标名由配置提供，内核不内置任何领域词表。
/// </summary>
public static class ReactivePolicyParser
{
    public static ReactivePolicy Parse(JsonElement root, string invalidPrefix = "reactive-policy-config-invalid")
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(invalidPrefix + ": root must be object");
        if (!root.TryGetProperty("policyVersion", out var versionElement) ||
            versionElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(versionElement.GetString()))
            throw new InvalidOperationException(invalidPrefix + ": policyVersion missing");

        var thresholds = new Dictionary<string, double>(StringComparer.Ordinal);
        if (root.TryGetProperty("presetThresholds", out var thresholdsElement) &&
            thresholdsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in thresholdsElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDouble(out var value))
                    thresholds[property.Name] = value;
            }
        }

        var rules = new List<ReactiveTriggerRule>();
        if (root.TryGetProperty("rules", out var rulesElement) && rulesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var rule in rulesElement.EnumerateArray())
            {
                if (rule.ValueKind != JsonValueKind.Object) continue;
                var ruleId = RequiredString(rule, "ruleId", invalidPrefix);
                var action = RequiredString(rule, "action", invalidPrefix);
                var priority = rule.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Number &&
                               p.TryGetInt32(out var priorityValue) ? priorityValue : 0;
                var preset = rule.TryGetProperty("preset", out var presetElement) &&
                             presetElement.ValueKind == JsonValueKind.String ? presetElement.GetString() : null;
                var enabled = !rule.TryGetProperty("enabled", out var enabledElement) ||
                              enabledElement.ValueKind != JsonValueKind.False;

                var conditions = new List<MetricCondition>();
                if (rule.TryGetProperty("conditions", out var conditionsElement) &&
                    conditionsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var condition in conditionsElement.EnumerateArray())
                    {
                        if (condition.ValueKind != JsonValueKind.Object) continue;
                        var metric = RequiredString(condition, "metric", invalidPrefix);
                        if (!condition.TryGetProperty("comparison", out var comparisonElement) ||
                            comparisonElement.ValueKind != JsonValueKind.String ||
                            !Enum.TryParse<MetricComparison>(comparisonElement.GetString(), true, out var comparison))
                            throw new InvalidOperationException(invalidPrefix + ": comparison for " + metric);
                        double? threshold = null;
                        if (condition.TryGetProperty("threshold", out var thresholdElement) &&
                            thresholdElement.ValueKind == JsonValueKind.Number &&
                            thresholdElement.TryGetDouble(out var thresholdValue))
                            threshold = thresholdValue;
                        conditions.Add(new MetricCondition(metric, comparison, threshold));
                    }
                }

                var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                if (rule.TryGetProperty("parameters", out var parametersElement) &&
                    parametersElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in parametersElement.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.String)
                            parameters[property.Name] = property.Value.GetString() ?? string.Empty;
                        else if (property.Value.ValueKind == JsonValueKind.Number)
                            parameters[property.Name] = property.Value.GetRawText();
                    }
                }
                foreach (var property in rule.EnumerateObject())
                {
                    if (property.NameEquals("ruleId") || property.NameEquals("action") ||
                        property.NameEquals("priority") || property.NameEquals("preset") ||
                        property.NameEquals("enabled") || property.NameEquals("conditions") ||
                        property.NameEquals("parameters"))
                        continue;
                    if (property.Value.ValueKind == JsonValueKind.String)
                        parameters[property.Name] = property.Value.GetString() ?? string.Empty;
                    else if (property.Value.ValueKind == JsonValueKind.Number)
                        parameters[property.Name] = property.Value.GetRawText();
                }
                rules.Add(new ReactiveTriggerRule(ruleId, action, conditions, priority, preset, enabled,
                    parameters.Count == 0 ? null : parameters));
            }
        }

        return new ReactivePolicy(versionElement.GetString()!, rules, thresholds);
    }

    private static string RequiredString(JsonElement element, string name, string invalidPrefix)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException(invalidPrefix + ": missing " + name);
        return value.GetString()!;
    }
}
