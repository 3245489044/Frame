using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Plate.Distill.JsonNodeAccess;

namespace Plate.Distill;

/// <summary>效果规格的 JSON 读写：通用窗口/护栏结构，业务流程字段由调用方持有。</summary>
public static class EffectSpecJson
{
    public static EvaluationWindowSpec ParseWindow(JsonNode? node, EvaluationWindowSpec fallback)
    {
        if (node is null) return fallback;
        if (node is JsonObject obj)
        {
            var kind = (Text(obj["kind"]) ?? fallback.Kind).Trim().ToLowerInvariant();
            if (kind is not ("runs" or "days")) kind = fallback.Kind;
            var size = Number(obj["size"]) ?? fallback.Size;
            if (size <= 0 || double.IsNaN(size) || double.IsInfinity(size)) size = fallback.Size;
            var minSamplesRaw = Number(obj["minSamples"]);
            var minSamples = minSamplesRaw.HasValue
                ? (int)Math.Clamp(Math.Round(minSamplesRaw.Value), 0, 1000000)
                : fallback.MinSamples;
            return new EvaluationWindowSpec(kind, size, minSamples);
        }
        var text = Text(node) ?? string.Empty;
        var match = Regex.Match(text, "(\\d+)\\s*([dr])", RegexOptions.IgnoreCase);
        if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            var kind = match.Groups[2].Value.Equals("r", StringComparison.OrdinalIgnoreCase) ? "runs" : "days";
            return new EvaluationWindowSpec(kind, parsed, fallback.MinSamples);
        }
        return fallback;
    }

    public static IReadOnlyList<GuardrailSpec> ParseGuardrails(JsonNode? node)
    {
        if (node is not JsonArray array) return Array.Empty<GuardrailSpec>();
        var result = new List<GuardrailSpec>();
        foreach (var item in array)
        {
            if (item is JsonObject obj)
            {
                var metric = Text(obj["metric"]);
                var direction = (Text(obj["direction"]) ?? string.Empty).Trim().ToLowerInvariant();
                var threshold = Number(obj["threshold"]);
                if (!string.IsNullOrWhiteSpace(metric) && direction is ("not-down" or "not-up") && threshold.HasValue)
                    result.Add(new GuardrailSpec(metric!, metric, direction, threshold));
            }
            else
            {
                var raw = Text(item);
                if (!string.IsNullOrWhiteSpace(raw))
                    result.Add(new GuardrailSpec(raw!, null, null, null));
            }
        }
        return result;
    }

    public static JsonArray ToGuardrailArray(IReadOnlyList<GuardrailSpec> guardrails)
    {
        var array = new JsonArray();
        foreach (var guardrail in guardrails)
        {
            if (guardrail.Quantifiable)
            {
                array.Add(new JsonObject
                {
                    ["metric"] = guardrail.Metric,
                    ["direction"] = guardrail.Direction,
                    ["threshold"] = guardrail.Threshold!.Value,
                });
            }
            else
            {
                array.Add(guardrail.Raw);
            }
        }
        return array;
    }
    public static JsonObject BuildVerificationSnapshot(
        string atUtc,
        string verdict,
        string metric,
        double? current,
        double threshold,
        double? baseline,
        int? sampleCount,
        string? decidability,
        EvaluationWindowSpec window,
        string? failedGuardrail,
        string reason,
        string factsDigest)
    {
        var snapshot = new JsonObject
        {
            ["atUtc"] = atUtc,
            ["verdict"] = verdict,
            ["metric"] = metric,
            ["current"] = current,
            ["expectedThreshold"] = threshold,
            ["baseline"] = baseline,
            ["sampleCount"] = sampleCount,
            ["decidability"] = decidability,
            ["window"] = new JsonObject
            {
                ["kind"] = window.Kind,
                ["size"] = window.Size,
                ["minSamples"] = window.MinSamples,
            },
            ["failedGuardrails"] = ToJsonArray(failedGuardrail is null ? Array.Empty<string>() : new[] { failedGuardrail }),
            ["reason"] = reason,
            ["factsDigest"] = factsDigest,
        };
        snapshot["digest"] = DistillDigests.Sha256(snapshot.ToJsonString());
        return snapshot;
    }

}
