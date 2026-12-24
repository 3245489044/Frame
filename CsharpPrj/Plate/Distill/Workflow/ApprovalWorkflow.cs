using System;
using System.Collections.Generic;
using System.Globalization;

namespace Plate.Distill;

public sealed record ActorPolicy(
    IReadOnlySet<string> AutomatedRoles,
    IReadOnlyList<string> AutomatedMarkers)
{
    public bool IsAutomated(string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) return true;
        var normalized = actor.Trim().ToLowerInvariant();
        if (normalized.StartsWith("human:", StringComparison.Ordinal)) return false;
        if (AutomatedRoles.Contains(normalized)) return true;
        foreach (var marker in AutomatedMarkers)
        {
            if (!string.IsNullOrWhiteSpace(marker) && normalized.Contains(marker, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}

/// <summary>通用提案/发现状态机转移表；状态字符串由通用生命周期约定定义。</summary>
public static class ApprovalWorkflow
{
    private static readonly IReadOnlyDictionary<string, HashSet<string>> ProposalTransitions =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["proposed"] = new(StringComparer.Ordinal) { "accepted", "rejected" },
            ["accepted"] = new(StringComparer.Ordinal) { "applied", "rolledback", "rejected" },
            ["applied"] = new(StringComparer.Ordinal) { "rolledback" },
            ["rolledback"] = new(StringComparer.Ordinal) { "proposed" },
        };

    private static readonly IReadOnlyDictionary<string, HashSet<string>> FindingTransitions =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["open"] = new(StringComparer.Ordinal) { "proposed", "accepted", "verified", "closed" },
            ["proposed"] = new(StringComparer.Ordinal) { "accepted", "verified", "regressed", "closed" },
            ["accepted"] = new(StringComparer.Ordinal) { "applied", "verified", "regressed", "closed" },
            ["applied"] = new(StringComparer.Ordinal) { "verified", "regressed", "closed" },
            ["verified"] = new(StringComparer.Ordinal) { "closed", "regressed" },
            ["regressed"] = new(StringComparer.Ordinal) { "proposed", "accepted", "verified", "closed" },
        };

    public static bool CanTransitionProposal(string from, string to)
        => string.Equals(from, to, StringComparison.Ordinal) ||
           (ProposalTransitions.TryGetValue(from, out var allowed) && allowed.Contains(to));

    public static bool CanTransitionFinding(string from, string to)
        => string.Equals(from, to, StringComparison.Ordinal) ||
           (FindingTransitions.TryGetValue(from, out var allowed) && allowed.Contains(to));

    public static bool IsNextCheckDue(string? nextCheckText, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(nextCheckText)) return true;
        return !DateTimeOffset.TryParse(nextCheckText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
               || parsed <= now;
    }
}
