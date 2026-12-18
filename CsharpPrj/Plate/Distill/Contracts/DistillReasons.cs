namespace Plate.Distill;

/// <summary>受控丢弃/拒绝/告警原因词表（所有排空路径必须落到这些可见原因之一）。</summary>
public static class DistillReasons
{
    public const string NullRecord = "null-record";
    public const string InvalidRecord = "invalid-record";
    public const string InvalidRecordId = "invalid-record-id";
    public const string DuplicateRecordId = "duplicate-record-id";
    public const string DuplicateDigest = "duplicate-digest";
    public const string MissingContentDigest = "missing-content-digest";
    public const string DuplicateRecord = "duplicate-record";
    public const string InvalidTokenEstimate = "invalid-token-estimate";
    public const string InvalidDecision = "invalid-decision";
    public const string InvalidAction = "invalid-action";
    public const string MaxItems = "max-items";
    public const string MaxTokens = "max-tokens";
    public const string TierLimit = "tier-limit";
    public const string KindBudget = "kind-budget";
    public const string BudgetExhausted = "budget-exhausted";
    public const string LowExpectedValue = "low-expected-value";
    public const string ProtectedEvidence = "protected-evidence";
    public const string MissingAssessment = "missing-assessment";
    public const string MergeTargetMissing = "merge-target-missing";
    public const string DiscardReasonMissing = "discard-reason-missing";
    public const string PromoteReasonMissing = "promote-reason-missing";
    public const string DecayStageMissing = "decay-stage-missing";
    public const string DecayReasonMissing = "decay-reason-missing";
    public const string NullCandidate = "null-candidate";
    public const string NoRule = "no-rule";
    public const string NotEligible = "not-eligible";
    public const string DecayRuleMissing = "decay-rule-missing";
}
