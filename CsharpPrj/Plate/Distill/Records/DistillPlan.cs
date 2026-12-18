using System.Collections.Generic;

namespace Plate.Distill;

public sealed record DistillKeep(
    string RecordId,
    ValueAssessment Assessment,
    IReadOnlyList<string> Reasons);

public sealed record DistillMerge(
    string RecordId,
    string MergeIntoRecordId,
    ValueAssessment Assessment,
    IReadOnlyList<string> Reasons);

public sealed record DistillDiscard(
    string RecordId,
    string Reason,
    ValueAssessment? Assessment);

public sealed record DistillPromote(
    string RecordId,
    ValueTier Tier,
    string Reason,
    ValueAssessment Assessment);

public sealed record DistillDecay(
    string RecordId,
    DecayStage Stage,
    string Reason,
    ValueAssessment? Assessment);

public sealed record DistillWarning(
    string Code,
    string? RecordId,
    string Message);

public sealed record DistillPlan(
    IReadOnlyList<DistillKeep> Keeps,
    IReadOnlyList<DistillMerge> Merges,
    IReadOnlyList<DistillDiscard> Discards,
    IReadOnlyList<DistillPromote> Promotions,
    IReadOnlyList<DistillDecay> Decays,
    IReadOnlyList<DistillWarning> Warnings,
    string PlanDigest,
    bool BudgetExhausted = false);
