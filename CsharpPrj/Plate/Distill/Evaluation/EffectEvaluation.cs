using System;
using System.Collections.Generic;
using System.Globalization;

namespace Plate.Distill;

public sealed record EvaluationWindowSpec(string Kind, double Size, int MinSamples)
{
    public static readonly EvaluationWindowSpec Default = new("days", 7d, 1);

    public string Describe()
        => Kind + ":" + Size.ToString("R", CultureInfo.InvariantCulture) + ":min=" +
           MinSamples.ToString(CultureInfo.InvariantCulture);
}

public sealed record GuardrailSpec(string Raw, string? Metric, string? Direction, double? Threshold)
{
    public bool Quantifiable =>
        !string.IsNullOrWhiteSpace(Metric) &&
        Direction is "not-down" or "not-up" &&
        Threshold.HasValue;
}

public sealed record EffectSpec(
    string Metric,
    string Direction,
    double Threshold,
    double? Baseline,
    EvaluationWindowSpec Window,
    IReadOnlyList<GuardrailSpec> Guardrails,
    string? DecidabilityRequired);

public sealed record EffectOutcome(
    string Verdict,
    string Reason,
    double? Current,
    string? FailedGuardrail,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 通用效果判定：主指标达标 ∧ 可量化护栏未破坏 ∧ 窗口完整 ∧ 可判定 ∧ 样本充足 → adopted；
/// 主指标/护栏明确破坏 → rolled_back；其余（缺失/证据不足/样本不足/不可判定）→ provisional。
/// 领域指标名、阈值与方向由调用方注入。
/// </summary>
public static class EffectEvaluator
{
    public static EffectOutcome Evaluate(
        EffectSpec spec,
        IReadOnlyDictionary<string, double> metrics,
        double? baseline,
        int? sampleCount,
        string? decidability)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(metrics);
        var warnings = new List<string>();
        var effectiveBaseline = baseline ?? spec.Baseline;
        if (!metrics.TryGetValue(spec.Metric, out var current) || double.IsNaN(current) || double.IsInfinity(current))
        {
            return new EffectOutcome(
                "provisional",
                "missing-metric:" + spec.Metric,
                null,
                null,
                warnings);
        }

        var passed = EvaluateDirection(spec.Direction, current, spec.Threshold, effectiveBaseline);
        if (!passed.HasValue)
        {
            return new EffectOutcome(
                "provisional",
                "unsupported-direction:" + spec.Direction,
                current,
                null,
                warnings);
        }
        if (!passed.Value)
        {
            return new EffectOutcome(
                "rolled_back",
                string.Create(CultureInfo.InvariantCulture,
                    $"{spec.Metric}={Format(current)} {spec.Direction} threshold={Format(spec.Threshold)} baseline={(effectiveBaseline.HasValue ? Format(effectiveBaseline.Value) : "none")} verdict=rolled_back"),
                current,
                null,
                warnings);
        }

        foreach (var guardrail in spec.Guardrails ?? Array.Empty<GuardrailSpec>())
        {
            if (guardrail is null || !guardrail.Quantifiable) continue;
            if (!metrics.TryGetValue(guardrail.Metric!, out var guardValue) ||
                double.IsNaN(guardValue) || double.IsInfinity(guardValue))
            {
                return new EffectOutcome(
                    "provisional",
                    "missing-guardrail-metric:" + guardrail.Metric,
                    current,
                    null,
                    warnings);
            }
            var guardPassed = guardrail.Direction == "not-down"
                ? guardValue >= guardrail.Threshold!.Value
                : guardValue <= guardrail.Threshold!.Value;
            if (!guardPassed)
            {
                return new EffectOutcome(
                    "rolled_back",
                    string.Create(CultureInfo.InvariantCulture,
                        $"guardrail-violated:{guardrail.Metric}={Format(guardValue)} {guardrail.Direction} {Format(guardrail.Threshold!.Value)}"),
                    current,
                    guardrail.Metric,
                    warnings);
            }
        }

        if (sampleCount.HasValue && spec.Window.MinSamples > 0 && sampleCount.Value < spec.Window.MinSamples)
        {
            return new EffectOutcome(
                "provisional",
                "insufficient-samples:" + sampleCount.Value.ToString(CultureInfo.InvariantCulture) + "<" +
                spec.Window.MinSamples.ToString(CultureInfo.InvariantCulture),
                current,
                null,
                warnings);
        }

        if (spec.DecidabilityRequired == "Decidable" &&
            !string.IsNullOrWhiteSpace(decidability) &&
            !string.Equals(decidability, "Decidable", StringComparison.OrdinalIgnoreCase))
        {
            return new EffectOutcome(
                "provisional",
                "decidability-insufficient:" + decidability,
                current,
                null,
                warnings);
        }

        var reason = string.Create(CultureInfo.InvariantCulture,
            $"{spec.Metric}={Format(current)} {spec.Direction} threshold={Format(spec.Threshold)} baseline={(effectiveBaseline.HasValue ? Format(effectiveBaseline.Value) : "none")} verdict=adopted");
        return new EffectOutcome("adopted", reason, current, null, warnings);
    }

    public static bool? EvaluateDirection(string direction, double current, double threshold, double? baseline)
        => direction switch
        {
            "up" => current >= threshold,
            "down" => current <= threshold,
            "not-down" => current >= (baseline ?? threshold),
            "not-up" => current <= (baseline ?? threshold),
            _ => null,
        };

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
