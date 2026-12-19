using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Plate.Distill;

public enum MetricComparison
{
    GreaterThan = 0,
    GreaterThanOrEqual = 1,
    LessThan = 2,
    LessThanOrEqual = 3,
    Equal = 4,
    NotEqual = 5,
}

/// <summary>声明式指标条件；Threshold 为空时从 PresetThresholds 取框架预设阈值，缺阈值显式失败。</summary>
public sealed record MetricCondition(
    string Metric,
    MetricComparison Comparison,
    double? Threshold = null);

public sealed record ReactiveTriggerRule(
    string RuleId,
    string Action,
    IReadOnlyList<MetricCondition> Conditions,
    int Priority = 0,
    string? Preset = null,
    bool Enabled = true,
    IReadOnlyDictionary<string, string>? Parameters = null);

public sealed record ReactivePolicy(
    string PolicyVersion,
    IReadOnlyList<ReactiveTriggerRule> Rules,
    IReadOnlyDictionary<string, double>? PresetThresholds = null);

public sealed record ReactiveTriggerDecision(
    string RuleId,
    string Action,
    int Priority,
    bool Triggered,
    string Reason,
    IReadOnlyList<string> MissingMetrics,
    IReadOnlyDictionary<string, string>? Parameters = null);

public sealed record ReactiveTriggerPlan(
    IReadOnlyList<ReactiveTriggerDecision> Decisions,
    IReadOnlyList<ReactiveTriggerDecision> Triggered,
    IReadOnlyList<string> Warnings,
    string PlanDigest)
{
    public bool AnyTriggered => Triggered.Count > 0;
}

/// <summary>
/// 反应式触发器：Agent 运行时提供指标 → 声明式规则 × 框架预设阈值 → 自动产出待执行动作计划。
/// 纯机械求值，零 IO/时钟；触发动作只决定“何时执行”，语义裁决仍归 LLM。
/// </summary>
public static class ReactiveTriggerEvaluator
{
    private const double Epsilon = 1e-9;

    public static ReactiveTriggerPlan Evaluate(
        IReadOnlyDictionary<string, double> metrics,
        ReactivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(policy);
        if (string.IsNullOrWhiteSpace(policy.PolicyVersion))
            throw new ArgumentException("reactive-policy-version-empty", nameof(policy));

        var decisions = new List<ReactiveTriggerDecision>();
        var warnings = new List<string>();
        foreach (var rule in policy.Rules ?? Array.Empty<ReactiveTriggerRule>())
        {
            if (rule is null)
            {
                warnings.Add("reactive-rule-null");
                continue;
            }
            if (string.IsNullOrWhiteSpace(rule.RuleId) || string.IsNullOrWhiteSpace(rule.Action))
            {
                warnings.Add("reactive-rule-invalid:" + (rule.RuleId ?? string.Empty));
                continue;
            }
            if (!rule.Enabled)
            {
                decisions.Add(new ReactiveTriggerDecision(rule.RuleId, rule.Action, rule.Priority,
                    false, "rule-disabled", Array.Empty<string>(), rule.Parameters));
                continue;
            }
            var conditions = rule.Conditions ?? Array.Empty<MetricCondition>();
            if (conditions.Count == 0)
            {
                warnings.Add("reactive-rule-no-conditions:" + rule.RuleId);
                decisions.Add(new ReactiveTriggerDecision(rule.RuleId, rule.Action, rule.Priority,
                    false, "no-conditions", Array.Empty<string>(), rule.Parameters));
                continue;
            }

            var missing = new List<string>();
            var failedReason = (string?)null;
            foreach (var condition in conditions)
            {
                if (condition is null || string.IsNullOrWhiteSpace(condition.Metric))
                {
                    warnings.Add("reactive-condition-invalid:" + rule.RuleId);
                    failedReason ??= "invalid-condition";
                    continue;
                }
                if (!metrics.TryGetValue(condition.Metric, out var actual) ||
                    double.IsNaN(actual) || double.IsInfinity(actual))
                {
                    if (!missing.Contains(condition.Metric, StringComparer.Ordinal))
                        missing.Add(condition.Metric);
                    continue;
                }
                double? threshold = condition.Threshold;
                if (!threshold.HasValue && policy.PresetThresholds is not null &&
                    policy.PresetThresholds.TryGetValue(condition.Metric, out var preset))
                    threshold = preset;
                if (!threshold.HasValue)
                {
                    warnings.Add("reactive-threshold-missing:" + rule.RuleId + ":" + condition.Metric);
                    failedReason ??= "threshold-missing:" + condition.Metric;
                    continue;
                }
                if (!Matches(actual, condition.Comparison, threshold.Value))
                {
                    failedReason ??= "condition-failed:" + condition.Metric + "=" +
                        actual.ToString("R", CultureInfo.InvariantCulture) + " " + condition.Comparison +
                        " " + threshold.Value.ToString("R", CultureInfo.InvariantCulture);
                }
            }

            var triggered = missing.Count == 0 && failedReason is null;
            var reason = triggered
                ? "matched"
                : failedReason ?? "missing-metric:" + string.Join(",", missing);
            decisions.Add(new ReactiveTriggerDecision(rule.RuleId, rule.Action, rule.Priority,
                triggered, reason, missing, rule.Parameters));
        }

        var triggeredDecisions = decisions.Where(d => d.Triggered)
            .OrderByDescending(d => d.Priority)
            .ThenBy(d => d.RuleId, StringComparer.Ordinal)
            .ToList();
        var digest = ComputeDigest(policy.PolicyVersion, triggeredDecisions);
        return new ReactiveTriggerPlan(decisions, triggeredDecisions, warnings, digest);
    }

    private static bool Matches(double actual, MetricComparison comparison, double threshold)
        => comparison switch
        {
            MetricComparison.GreaterThan => actual > threshold,
            MetricComparison.GreaterThanOrEqual => actual >= threshold - Epsilon,
            MetricComparison.LessThan => actual < threshold,
            MetricComparison.LessThanOrEqual => actual <= threshold + Epsilon,
            MetricComparison.Equal => Math.Abs(actual - threshold) <= Epsilon,
            MetricComparison.NotEqual => Math.Abs(actual - threshold) > Epsilon,
            _ => false,
        };

    private static string ComputeDigest(string policyVersion, IReadOnlyList<ReactiveTriggerDecision> triggered)
    {
        var builder = new StringBuilder();
        builder.Append(policyVersion).Append('\n');
        foreach (var item in triggered)
        {
            builder.Append(item.RuleId).Append('|').Append(item.Action).Append('|')
                .Append(item.Priority.ToString(CultureInfo.InvariantCulture));
            if (item.Parameters is { Count: > 0 })
            {
                builder.Append('|');
                builder.Append(string.Join(",", item.Parameters
                    .OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => p.Key + "=" + p.Value)));
            }
            builder.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }
}

/// <summary>框架预设的动作名/指标名与默认高效策略（显式选用，不隐式兜底）。</summary>
public static class DistillReactivePresets
{
    public const string ActionRunDistill = "run-distill";
    public const string ActionPromoteAssets = "promote-assets";
    public const string ActionMaterializeDerived = "materialize-derived";
    public const string ActionCompactAssets = "compact-assets";
    public const string ActionRecallRelevant = "recall-relevant";
    public const string ActionEnumerateDecay = "enumerate-decay";

    public const string MetricPendingRecords = "pending_records";
    public const string MetricPendingAssets = "pending_assets";
    public const string MetricPendingDerived = "pending_derived";
    public const string MetricRunSucceeded = "run_succeeded";
    public const string MetricBudgetUtilization = "budget_utilization";
    public const string MetricStaleRatio = "stale_ratio";
    public const string MetricSchemaFailureRate = "schema_failure_rate";
    public const string MetricReuseCount = "reuse_count";

    public static ReactivePolicy CostEfficient(string policyVersion)
        => new(
            policyVersion,
            new[]
            {
                new ReactiveTriggerRule(
                    "distill-when-budget-available",
                    ActionRunDistill,
                    new[]
                    {
                        new MetricCondition(MetricPendingRecords, MetricComparison.GreaterThanOrEqual),
                        new MetricCondition(MetricBudgetUtilization, MetricComparison.LessThanOrEqual),
                    },
                    Priority: 100,
                    Preset: "cost-efficient"),
                new ReactiveTriggerRule(
                    "promote-assets-when-succeeded",
                    ActionPromoteAssets,
                    new[]
                    {
                        new MetricCondition(MetricPendingAssets, MetricComparison.GreaterThanOrEqual),
                        new MetricCondition(MetricRunSucceeded, MetricComparison.GreaterThanOrEqual),
                        new MetricCondition(MetricSchemaFailureRate, MetricComparison.LessThanOrEqual),
                        new MetricCondition(MetricBudgetUtilization, MetricComparison.LessThanOrEqual),
                    },
                    Priority: 90,
                    Preset: "cost-efficient"),
                new ReactiveTriggerRule(
                    "materialize-derived-when-pending",
                    ActionMaterializeDerived,
                    new[]
                    {
                        new MetricCondition(MetricPendingDerived, MetricComparison.GreaterThanOrEqual),
                        new MetricCondition(MetricBudgetUtilization, MetricComparison.LessThanOrEqual),
                    },
                    Priority: 80,
                    Preset: "cost-efficient"),
                new ReactiveTriggerRule(
                    "compact-when-stale",
                    ActionCompactAssets,
                    new[]
                    {
                        new MetricCondition(MetricStaleRatio, MetricComparison.GreaterThanOrEqual),
                        new MetricCondition(MetricPendingAssets, MetricComparison.GreaterThanOrEqual),
                        new MetricCondition(MetricBudgetUtilization, MetricComparison.LessThanOrEqual),
                    },
                    Priority: 70,
                    Preset: "cost-efficient"),
            },
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
                [MetricPendingRecords] = 1,
                [MetricPendingAssets] = 1,
                [MetricPendingDerived] = 1,
                [MetricRunSucceeded] = 1,
                [MetricBudgetUtilization] = 0.85,
                [MetricSchemaFailureRate] = 0.05,
                [MetricStaleRatio] = 0.35,
            });
}
