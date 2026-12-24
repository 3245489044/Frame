using System;
using System.Collections.Generic;

namespace Plate.Distill;

public enum RunOutcomeKind
{
    Succeeded = 0,
    Partial = 1,
    Failure = 2,
    Aborted = 3,
}

public sealed record RunOutcomeRules(IReadOnlyList<string> InfrastructureMarkers);

/// <summary>运行终态分类：基础设施失败中性（Aborted），业务失败才 Failure；标记表由调用方注入。</summary>
public static class RunOutcomeClassifier
{
    public static bool IsInfrastructureFailure(
        RunOutcomeRules rules,
        string? status,
        string? stopReason,
        string? failureCategory,
        IEnumerable<string>? warnings)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var parts = new List<string> { stopReason ?? string.Empty, failureCategory ?? string.Empty };
        if (warnings is not null) parts.AddRange(warnings);
        var text = string.Join("|", parts).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var marker in rules.InfrastructureMarkers ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(marker) && text.Contains(marker.ToLowerInvariant(), StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static RunOutcomeKind Classify(
        RunOutcomeRules rules,
        string? status,
        string? stopReason,
        string? failureCategory,
        IEnumerable<string>? warnings)
    {
        var state = (status ?? string.Empty).Trim().ToLowerInvariant();
        if (state is "succeeded" or "success" or "completed") return RunOutcomeKind.Succeeded;
        if (state.StartsWith("partial", StringComparison.Ordinal)) return RunOutcomeKind.Partial;
        if (state is "canceled" or "cancelled") return RunOutcomeKind.Aborted;
        if (state is "failed" or "failure" or "error" or "timeout")
            return IsInfrastructureFailure(rules, status, stopReason, failureCategory, warnings)
                ? RunOutcomeKind.Aborted
                : RunOutcomeKind.Failure;
        return RunOutcomeKind.Aborted;
    }
}
