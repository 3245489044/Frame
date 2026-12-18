using System.Collections.Generic;

namespace Plate.Distill;

/// <summary>可见丢弃/跳过原因（机械上限、去重、保护上限、非法输入）。</summary>
public sealed record DistillDrop(string ItemId, string Reason);

public sealed record DistillCandidateRef(
    string RecordId,
    string? ContentDigest,
    int TokenEstimate,
    string Kind = "",
    ValueTier? Tier = null,
    double? Score = null);

public sealed record RecallBudget(
    int MaxTokens,
    int MaxItems,
    IReadOnlyDictionary<string, int>? PerKindMaxTokens = null,
    IReadOnlyDictionary<ValueTier, int>? PerTierMaxItems = null);

public sealed record RecallPlan(
    IReadOnlyList<DistillCandidateRef> Selected,
    IReadOnlyList<DistillDrop> Drops,
    int UsedTokens,
    bool BudgetExhausted);
