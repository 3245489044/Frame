using System;
using System.Collections.Generic;

namespace Plate.Distill;

public sealed record ActionEffectSpec(string Metric, string Direction, double Threshold, double? Baseline);

public sealed record ActionEffectResult(
    string Metric,
    string Direction,
    double Threshold,
    double? Baseline,
    double Current,
    bool Passed);

public sealed record ActionEffectBatch(
    string? ProvisionalReason,
    string PrimaryMetric,
    string PrimaryDirection,
    double? PrimaryThreshold,
    double? PrimaryBaseline,
    double? PrimaryCurrent,
    bool AllAbsent,
    IReadOnlyList<ActionEffectResult> Results);

/// <summary>多条动作效果的原子/顺序评估：任一条缺指标/方向非法/效果无效即整体 provisional，不产生部分结果。</summary>
public static class EffectBatchEvaluator
{
    public static ActionEffectBatch EvaluateActions(
        IReadOnlyList<ActionEffectSpec> actions,
        IReadOnlyDictionary<string, double> metrics)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(metrics);
        var results = new List<ActionEffectResult>(actions.Count);
        var primaryMetric = string.Empty;
        var primaryDirection = string.Empty;
        double? primaryThreshold = null;
        double? primaryBaseline = null;
        double? primaryCurrent = null;
        var allAbsent = true;

        foreach (var action in actions)
        {
            if (action is null || string.IsNullOrWhiteSpace(action.Metric))
                return new ActionEffectBatch("invalid-effect", primaryMetric, primaryDirection,
                    primaryThreshold, primaryBaseline, primaryCurrent, allAbsent, Array.Empty<ActionEffectResult>());
            if (primaryMetric.Length == 0)
            {
                primaryMetric = action.Metric;
                primaryDirection = action.Direction;
                primaryThreshold = action.Threshold;
                primaryBaseline = action.Baseline;
            }
            if (!metrics.TryGetValue(action.Metric, out var current))
                return new ActionEffectBatch("missing-metric:" + action.Metric, primaryMetric, primaryDirection,
                    primaryThreshold, primaryBaseline, primaryCurrent, allAbsent, Array.Empty<ActionEffectResult>());
            var passed = EffectEvaluator.EvaluateDirection(action.Direction, current, action.Threshold, action.Baseline);
            if (!passed.HasValue)
                return new ActionEffectBatch("unsupported-direction:" + action.Direction, primaryMetric, primaryDirection,
                    primaryThreshold, primaryBaseline, primaryCurrent, allAbsent, Array.Empty<ActionEffectResult>());
            primaryCurrent ??= current;
            if (!passed.Value) allAbsent = false;
            results.Add(new ActionEffectResult(action.Metric, action.Direction, action.Threshold,
                action.Baseline, current, passed.Value));
        }

        return new ActionEffectBatch(null, primaryMetric, primaryDirection, primaryThreshold, primaryBaseline,
            primaryCurrent, allAbsent, results);
    }
}
