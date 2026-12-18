using System;
using System.Collections.Generic;
using System.Linq;

namespace Plate.Distill;

/// <summary>召回/装配预算机械上限：按 LLM 给出的 Tier/Score 排序并截断，所有丢弃带 Reason。</summary>
public static class RecallBudgetPlanner
{
    public static RecallPlan Plan(IReadOnlyList<DistillCandidateRef> candidates, RecallBudget budget)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(budget);
        if (budget.MaxTokens < 0) throw new ArgumentOutOfRangeException(nameof(budget.MaxTokens));
        if (budget.MaxItems < 0) throw new ArgumentOutOfRangeException(nameof(budget.MaxItems));

        var ordered = candidates.Where(c => c is not null)
            .OrderByDescending(c => c.Tier.HasValue ? (int)c.Tier.Value : -1)
            .ThenByDescending(c => c.Score ?? double.MinValue)
            .ThenBy(c => c.RecordId ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(c => c.ContentDigest ?? string.Empty, StringComparer.Ordinal)
            .ToList();
        var selected = new List<DistillCandidateRef>();
        var drops = new List<DistillDrop>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var perTier = new Dictionary<ValueTier, int>();
        var perKindTokens = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var used = 0;
        var exhausted = false;

        foreach (var candidate in ordered)
        {
            if (string.IsNullOrWhiteSpace(candidate.RecordId))
            {
                drops.Add(new DistillDrop(string.Empty, "invalid-record-id"));
                continue;
            }
            if (!seenIds.Add(candidate.RecordId))
            {
                drops.Add(new DistillDrop(candidate.RecordId, "duplicate-record"));
                continue;
            }
            if (candidate.TokenEstimate < 0)
            {
                drops.Add(new DistillDrop(candidate.RecordId, "invalid-token-estimate"));
                continue;
            }
            if (selected.Count >= budget.MaxItems)
            {
                drops.Add(new DistillDrop(candidate.RecordId, "max-items"));
                exhausted = true;
                continue;
            }
            if (candidate.Tier.HasValue && budget.PerTierMaxItems is not null &&
                budget.PerTierMaxItems.TryGetValue(candidate.Tier.Value, out var tierLimit))
            {
                var tierCount = perTier.TryGetValue(candidate.Tier.Value, out var currentTier) ? currentTier : 0;
                if (tierCount >= tierLimit)
                {
                    drops.Add(new DistillDrop(candidate.RecordId, "tier-limit"));
                    exhausted = true;
                    continue;
                }
            }
            var kind = candidate.Kind ?? string.Empty;
            if (budget.PerKindMaxTokens is not null &&
                budget.PerKindMaxTokens.TryGetValue(kind, out var kindLimit))
            {
                var kindUsed = perKindTokens.TryGetValue(kind, out var currentKind) ? currentKind : 0;
                if (kindUsed + candidate.TokenEstimate > kindLimit)
                {
                    drops.Add(new DistillDrop(candidate.RecordId, "kind-budget"));
                    exhausted = true;
                    continue;
                }
            }
            if (used + candidate.TokenEstimate > budget.MaxTokens)
            {
                drops.Add(new DistillDrop(candidate.RecordId, "max-tokens"));
                exhausted = true;
                continue;
            }

            selected.Add(candidate);
            used += candidate.TokenEstimate;
            perTier[candidate.Tier ?? ValueTier.Raw] =
                (perTier.TryGetValue(candidate.Tier ?? ValueTier.Raw, out var existing) ? existing : 0) + 1;
            perKindTokens[kind] = (perKindTokens.TryGetValue(kind, out var kindUsedNow) ? kindUsedNow : 0) + candidate.TokenEstimate;
        }

        return new RecallPlan(selected, drops, used, exhausted);
    }
}
