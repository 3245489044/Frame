namespace Share.DataSlice.Audit;

/// <summary>合同求值（纯函数）：指标 + 合同 → 三态裁决。禁止 IO、禁止读执行者叙述。</summary>
public static class SliceContractEvaluator
{
    public static SliceVerdict Evaluate(
        SliceContract contract,
        SliceDelta delta,
        IReadOnlyList<GapRecord>? gaps = null,
        IReadOnlyList<SliceRef>? refs = null,
        IReadOnlyDictionary<string, SlicePolicy>? policies = null)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(delta);

        var facts = FactsOf(delta);
        var violations = new List<string>();
        var undecidable = new List<string>();

        if (!delta.Decidable)
        {
            undecidable.Add("delta-undecidable:" + (delta.Reason ?? "unknown"));
            return SliceVerdict.Undecidable(undecidable, facts);
        }

        if (delta.Granularity == SliceGranularity.Undecidable)
        {
            undecidable.Add("granularity-undecidable");
        }

        if (contract.RequireIntegrity && gaps is { Count: > 0 })
        {
            undecidable.Add("integrity-gap:" + gaps.Count);
        }

        foreach (var forbid in contract.Forbids)
        {
            if (delta.Entries.Any(e => string.Equals(e.Table, forbid.Table, StringComparison.Ordinal)))
            {
                violations.Add($"forbid-table:{forbid.Table}:{forbid.Role}");
            }
        }

        foreach (var requirement in contract.Requirements)
        {
            switch (requirement.Kind)
            {
                case SliceRequirementKind.NonEmptySegment:
                    if (delta.Stats.ChangedKeys > 0) break;
                    if (contract.AllowEmptySegment && HasEmptyExcuse(refs, contract.EmptyExcuseSuffix)) break;
                    violations.Add("empty-segment");
                    break;

                case SliceRequirementKind.AppendOnly:
                    if (delta.Stats.NonInsertOps > requirement.Threshold)
                    {
                        violations.Add($"append-only-violation:{delta.Stats.NonInsertOps}");
                    }

                    break;

                case SliceRequirementKind.ProjectionFollowsTruth:
                    EvaluateProjection(delta, policies, violations);
                    break;

                case SliceRequirementKind.CauseCoverage:
                    var threshold = Math.Max(contract.MinCauseCoverage, requirement.Threshold);
                    if (delta.Stats.CauseCoverage + 1e-9 < threshold)
                    {
                        violations.Add($"cause-coverage:{delta.Stats.CauseCoverage:0.###}<{threshold:0.###}");
                    }

                    break;

                case SliceRequirementKind.Integrity:
                    if (gaps is { Count: > 0 }) undecidable.Add("integrity-gap:" + gaps.Count);
                    break;

                default:
                    undecidable.Add("unknown-requirement:" + requirement.Kind);
                    break;
            }
        }

        if (undecidable.Count > 0) return SliceVerdict.Undecidable(undecidable, facts);
        return violations.Count > 0 ? SliceVerdict.Fail(violations, facts) : SliceVerdict.Pass(facts);
    }

    private static void EvaluateProjection(
        SliceDelta delta,
        IReadOnlyDictionary<string, SlicePolicy>? policies,
        List<string> violations)
    {
        if (policies is null) return;
        var truthChanged = false;
        var projectionChanged = false;
        foreach (var entry in delta.Entries)
        {
            var role = PolicyFor(policies, entry.Table).Role;
            if (role == SliceTableRole.Truth) truthChanged = true;
            if (role == SliceTableRole.Projection) projectionChanged = true;
        }

        if (projectionChanged && !truthChanged) violations.Add("projection-drift");
    }

    private static bool HasEmptyExcuse(IReadOnlyList<SliceRef>? refs, string suffix)
        => !string.IsNullOrEmpty(suffix)
           && refs is not null
           && refs.Any(r => r.Name.EndsWith(suffix, StringComparison.Ordinal));

    private static SlicePolicy PolicyFor(IReadOnlyDictionary<string, SlicePolicy> policies, string table)
        => policies.TryGetValue(table, out var policy) ? policy : SlicePolicy.Default;

    private static IReadOnlyDictionary<string, object?> FactsOf(SliceDelta delta)
        => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["decidable"] = delta.Decidable,
            ["reason"] = delta.Reason,
            ["granularity"] = delta.Granularity.ToString(),
            ["changes"] = delta.Stats.Changes,
            ["changedKeys"] = delta.Stats.ChangedKeys,
            ["added"] = delta.Stats.Added,
            ["removed"] = delta.Stats.Removed,
            ["changed"] = delta.Stats.Changed,
            ["netNoop"] = delta.Stats.NetNoop,
            ["tables"] = delta.Stats.Tables,
            ["nonInsertOps"] = delta.Stats.NonInsertOps,
            ["causeCoverage"] = delta.Stats.CauseCoverage,
        };
}
