using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Plate.Distill;

public sealed record OutputContractIssue(string Code, string Path, string Message);

public sealed record OutputContractResult(
    IReadOnlyList<DistillDecision> Decisions,
    IReadOnlyList<OutputContractIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
    public IReadOnlyList<OutputContractIssue> Errors => Issues;
}

/// <summary>LLM 原始输出契约校验：schema/必填/枚举/分数范围/证据字段存在性；不判语义对错、不改写裁决。</summary>
public static class OutputContractValidator
{
    public static OutputContractResult Validate(string rawJson, string? expectedPolicyVersion = null)
    {
        var issues = new List<OutputContractIssue>();
        var decisions = new List<DistillDecision>();
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            issues.Add(new OutputContractIssue("invalid_json", "$", "response is empty"));
            return new OutputContractResult(decisions, issues);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            issues.Add(new OutputContractIssue("invalid_json", "$", ex.Message));
            return new OutputContractResult(decisions, issues);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new OutputContractIssue("schema_root_type", "$", "root must be object"));
                return new OutputContractResult(decisions, issues);
            }
            if (!root.TryGetProperty("decisions", out var array) || array.ValueKind != JsonValueKind.Array)
            {
                issues.Add(new OutputContractIssue("schema_required", "$.decisions", "decisions array is required"));
                return new OutputContractResult(decisions, issues);
            }

            var index = 0;
            foreach (var item in array.EnumerateArray())
            {
                var path = "$.decisions[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
                var before = issues.Count;
                var decision = ParseDecision(item, path, expectedPolicyVersion, issues);
                if (issues.Count == before && decision is not null) decisions.Add(decision!);
                index++;
            }
        }

        return new OutputContractResult(decisions, issues);
    }

    private static DistillDecision? ParseDecision(
        JsonElement item, string path, string? expectedPolicyVersion, List<OutputContractIssue> issues)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            Issue(issues, "schema_type", path, "decision must be object");
            return null;
        }
        var recordId = RequiredNonEmptyString(item, "recordId", path, issues);
        var actionText = RequiredNonEmptyString(item, "action", path, issues);
        DistillAction action = default;
        if (actionText is not null && !TryEnum(actionText, out action))
            Issue(issues, "schema_enum", path + ".action", "unknown action: " + actionText);

        ValueAssessment? assessment = null;
        if (!item.TryGetProperty("assessment", out var assessmentElement) || assessmentElement.ValueKind != JsonValueKind.Object)
        {
            Issue(issues, "schema_required", path + ".assessment", "assessment object is required");
        }
        else
        {
            assessment = ParseAssessment(assessmentElement, path + ".assessment", expectedPolicyVersion, issues);
        }

        var reasons = RequiredStringArray(item, "reasons", path, issues, nonEmpty: true);
        var evidenceRefs = RequiredStringArray(item, "evidenceRefs", path, issues, nonEmpty: true);

        string? mergeInto = null;
        if (actionText is not null && TryEnum(actionText, out action) && action == DistillAction.Merge)
        {
            mergeInto = RequiredNonEmptyString(item, "mergeIntoRecordId", path, issues);
        }
        else if (item.TryGetProperty("mergeIntoRecordId", out var mergeElement))
        {
            if (mergeElement.ValueKind == JsonValueKind.String) mergeInto = mergeElement.GetString();
            else if (mergeElement.ValueKind != JsonValueKind.Null)
                Issue(issues, "schema_type", path + ".mergeIntoRecordId", "mergeIntoRecordId must be string");
        }

        DecayStage? decayStage = null;
        if (actionText is not null && TryEnum(actionText, out action) && action == DistillAction.Decay)
        {
            var stageText = RequiredNonEmptyString(item, "decayStage", path, issues);
            if (stageText is not null)
            {
                if (TryEnum(stageText, out DecayStage parsedStage)) decayStage = parsedStage;
                else Issue(issues, "schema_enum", path + ".decayStage", "unknown decayStage: " + stageText);
            }
        }
        else if (item.TryGetProperty("decayStage", out var stageElement) && stageElement.ValueKind == JsonValueKind.String)
        {
            if (TryEnum(stageElement.GetString(), out DecayStage parsedStage)) decayStage = parsedStage;
            else Issue(issues, "schema_enum", path + ".decayStage", "unknown decayStage");
        }

        DistilledData? distilled = null;
        if (item.TryGetProperty("distilled", out var distilledElement) && distilledElement.ValueKind != JsonValueKind.Null)
        {
            if (distilledElement.ValueKind != JsonValueKind.Object)
                Issue(issues, "schema_type", path + ".distilled", "distilled must be object");
            else
                distilled = ParseDistilledData(distilledElement, path + ".distilled", issues);
        }

        ImprovementVerdict? improvement = null;
        if (item.TryGetProperty("improvement", out var improvementElement) && improvementElement.ValueKind != JsonValueKind.Null)
        {
            if (improvementElement.ValueKind != JsonValueKind.Object)
                Issue(issues, "schema_type", path + ".improvement", "improvement must be object");
            else
                improvement = ParseImprovement(improvementElement, path + ".improvement", issues);
        }

        if (issues.Count > 0 && recordId is null) return null;
        if (recordId is null || actionText is null || assessment is null || reasons is null || evidenceRefs is null) return null;
        return new DistillDecision(
            recordId,
            action,
            assessment,
            distilled,
            mergeInto,
            improvement,
            reasons,
            evidenceRefs,
            decayStage);
    }

    private static ValueAssessment? ParseAssessment(
        JsonElement element, string path, string? expectedPolicyVersion, List<OutputContractIssue> issues)
    {
        var classText = RequiredNonEmptyString(element, "class", path, issues);
        var tierText = RequiredNonEmptyString(element, "tier", path, issues);
        var score = RequiredScore(element, "score", path, issues);
        var reason = RequiredNonEmptyString(element, "reason", path, issues);
        var flags = RequiredStringArray(element, "qualityFlags", path, issues, nonEmpty: false);
        var policyVersion = RequiredNonEmptyString(element, "policyVersion", path, issues);
        if (expectedPolicyVersion is not null && policyVersion is not null &&
            !string.Equals(expectedPolicyVersion, policyVersion, StringComparison.Ordinal))
        {
            Issue(issues, "policy_version_mismatch", path + ".policyVersion",
                $"expected={expectedPolicyVersion} actual={policyVersion}");
        }

        if (classText is null || !TryEnum(classText, out ValueClass valueClass))
        {
            if (classText is not null) Issue(issues, "schema_enum", path + ".class", "unknown class: " + classText);
            return null;
        }
        if (tierText is null || !TryEnum(tierText, out ValueTier tier))
        {
            if (tierText is not null) Issue(issues, "schema_enum", path + ".tier", "unknown tier: " + tierText);
            return null;
        }
        if (score is null || reason is null || flags is null || policyVersion is null) return null;
        return new ValueAssessment(valueClass, tier, score.Value, reason, flags, policyVersion);
    }

    private static DistilledData? ParseDistilledData(JsonElement element, string path, List<OutputContractIssue> issues)
    {
        var dataId = RequiredNonEmptyString(element, "dataId", path, issues);
        var teacherRecordId = RequiredNonEmptyString(element, "teacherRecordId", path, issues);
        var teacherDigest = RequiredNonEmptyString(element, "teacherDigest", path, issues);
        var content = RequiredNonEmptyString(element, "content", path, issues);
        var summary = OptionalString(element, "summary", path, issues);
        var structuredFields = OptionalStringMap(element, "structuredFields", path, issues);
        var evidenceRefs = RequiredStringArray(element, "evidenceRefs", path, issues, nonEmpty: true);
        var confidence = RequiredDoubleRange(element, "confidence", path, issues, 0d, 1d);
        var model = RequiredNonEmptyString(element, "model", path, issues);
        var modelVersion = RequiredNonEmptyString(element, "modelVersion", path, issues);
        var promptVersion = RequiredNonEmptyString(element, "promptVersion", path, issues);
        var policyVersion = RequiredNonEmptyString(element, "policyVersion", path, issues);
        var tokensIn = RequiredInt(element, "tokensIn", path, issues);
        var tokensOut = RequiredInt(element, "tokensOut", path, issues);
        if (dataId is null || teacherRecordId is null || teacherDigest is null || content is null ||
            evidenceRefs is null || confidence is null || model is null || modelVersion is null ||
            promptVersion is null || policyVersion is null || tokensIn is null || tokensOut is null)
            return null;
        return new DistilledData(
            dataId, teacherRecordId, teacherDigest, content, structuredFields, summary,
            evidenceRefs, confidence.Value, model, modelVersion, promptVersion, policyVersion,
            tokensIn.Value, tokensOut.Value);
    }

    private static ImprovementVerdict? ParseImprovement(JsonElement element, string path, List<OutputContractIssue> issues)
    {
        bool? improved = null;
        if (!element.TryGetProperty("improved", out var improvedElement) || improvedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            Issue(issues, "schema_type", path + ".improved", "improved must be boolean");
        else
            improved = improvedElement.GetBoolean();

        var score = RequiredDoubleRange(element, "score", path, issues, double.MinValue, double.MaxValue);
        var dimensions = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!element.TryGetProperty("dimensions", out var dimensionsElement) || dimensionsElement.ValueKind != JsonValueKind.Object)
        {
            Issue(issues, "schema_required", path + ".dimensions", "dimensions object is required");
        }
        else
        {
            foreach (var property in dimensionsElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetDouble(out var dimensionScore) ||
                    double.IsNaN(dimensionScore) || double.IsInfinity(dimensionScore))
                {
                    Issue(issues, "schema_type", path + ".dimensions." + property.Name, "dimension score must be finite number");
                    continue;
                }
                dimensions[property.Name] = dimensionScore;
            }
        }

        var reasons = RequiredStringArray(element, "reasons", path, issues, nonEmpty: true);
        var evidenceRefs = RequiredStringArray(element, "evidenceRefs", path, issues, nonEmpty: true);
        if (improved is null || score is null || reasons is null || evidenceRefs is null) return null;
        return new ImprovementVerdict(improved.Value, score.Value, dimensions, reasons, evidenceRefs);
    }

    private static string? RequiredNonEmptyString(JsonElement element, string name, string path, List<OutputContractIssue> issues)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            Issue(issues, "schema_required", path + "." + name, name + " string is required");
            return null;
        }
        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            Issue(issues, "schema_empty", path + "." + name, name + " must be non-empty");
            return null;
        }
        return text;
    }

    private static string? OptionalString(JsonElement element, string name, string path, List<OutputContractIssue> issues)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String)
        {
            Issue(issues, "schema_type", path + "." + name, name + " must be string or null");
            return null;
        }
        return value.GetString();
    }

    private static IReadOnlyDictionary<string, string>? OptionalStringMap(
        JsonElement element, string name, string path, List<OutputContractIssue> issues)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Object)
        {
            Issue(issues, "schema_type", path + "." + name, name + " must be object or null");
            return null;
        }
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                Issue(issues, "schema_type", path + "." + name + "." + property.Name, "value must be string");
                continue;
            }
            map[property.Name] = property.Value.GetString() ?? string.Empty;
        }
        return map;
    }

    private static List<string>? RequiredStringArray(
        JsonElement element, string name, string path, List<OutputContractIssue> issues, bool nonEmpty)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            Issue(issues, "schema_required", path + "." + name, name + " array is required");
            return null;
        }
        var list = new List<string>();
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            {
                Issue(issues, "schema_type", path + "." + name + "[" + index + "]", "array item must be non-empty string");
            }
            else
            {
                list.Add(item.GetString()!);
            }
            index++;
        }
        if (nonEmpty && list.Count == 0)
        {
            Issue(issues, "schema_empty", path + "." + name, name + " must not be empty");
            return null;
        }
        return list;
    }

    private static double? RequiredScore(JsonElement element, string name, string path, List<OutputContractIssue> issues)
        => RequiredDoubleRange(element, name, path, issues, 0d, 100d);

    private static double? RequiredDoubleRange(
        JsonElement element, string name, string path, List<OutputContractIssue> issues, double min, double max)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out var number) || double.IsNaN(number) || double.IsInfinity(number))
        {
            Issue(issues, "schema_type", path + "." + name, name + " finite number is required");
            return null;
        }
        if (number < min || number > max)
        {
            Issue(issues, "schema_range", path + "." + name, $"{name} out of range [{min},{max}]: {number}");
            return null;
        }
        return number;
    }

    private static int? RequiredInt(JsonElement element, string name, string path, List<OutputContractIssue> issues)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) || number < 0)
        {
            Issue(issues, "schema_type", path + "." + name, name + " non-negative integer is required");
            return null;
        }
        return number;
    }

    private static bool TryEnum<T>(string? text, out T value) where T : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!Enum.TryParse<T>(text, ignoreCase: true, out value)) return false;
        return Enum.IsDefined(typeof(T), value);
    }

    private static void Issue(List<OutputContractIssue> issues, string code, string path, string message)
        => issues.Add(new OutputContractIssue(code, path, message));
}
