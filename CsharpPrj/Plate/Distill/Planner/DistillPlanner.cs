using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Plate.Distill;

public sealed record DistillPlannerOptions(
    IReadOnlySet<string>? ProtectedKinds = null,
    int MaxPlanTokens = int.MaxValue);

/// <summary>按 LLM 决策展开 DistillPlan；框架只做机械保护上限与预算截断，不改写/不重算 LLM 裁决。</summary>
public static class DistillPlanner
{
    public static DistillPlan Plan(
        IReadOnlyList<DistillDecision> decisions,
        IReadOnlyList<DistillRecord>? records = null,
        DistillPlannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        options ??= new DistillPlannerOptions();
        if (options.MaxPlanTokens < 0) throw new ArgumentOutOfRangeException(nameof(options.MaxPlanTokens));
        var recordMap = new Dictionary<string, DistillRecord>(StringComparer.Ordinal);
        if (records is not null)
        {
            foreach (var record in records)
            {
                if (record is null || string.IsNullOrWhiteSpace(record.RecordId)) continue;
                recordMap.TryAdd(record.RecordId, record);
            }
        }

        var keeps = new List<DistillKeep>();
        var merges = new List<DistillMerge>();
        var discards = new List<DistillDiscard>();
        var promotions = new List<DistillPromote>();
        var decays = new List<DistillDecay>();
        var warnings = new List<DistillWarning>();
        var usedTokens = 0;
        var budgetExhausted = false;

        foreach (var decision in decisions)
        {
            if (decision is null || string.IsNullOrWhiteSpace(decision.RecordId))
            {
                warnings.Add(new DistillWarning("invalid-decision", decision?.RecordId, "decision or recordId missing"));
                continue;
            }
            recordMap.TryGetValue(decision.RecordId, out var record);
            var tokens = record?.TokenEstimate ?? 0;
            if (tokens < 0)
            {
                warnings.Add(new DistillWarning("invalid-token-estimate", decision.RecordId, "negative token estimate treated as 0"));
                tokens = 0;
            }
            if (usedTokens + tokens > options.MaxPlanTokens)
            {
                warnings.Add(new DistillWarning("budget-exhausted", decision.RecordId, "plan token budget exhausted"));
                budgetExhausted = true;
                continue;
            }
            var reasons = decision.Reasons ?? Array.Empty<string>();
            var assessment = decision.Assessment;
            switch (decision.Action)
            {
                case DistillAction.Keep:
                    if (assessment is null)
                    {
                        warnings.Add(new DistillWarning("missing-assessment", decision.RecordId, "keep requires assessment"));
                        continue;
                    }
                    keeps.Add(new DistillKeep(decision.RecordId, assessment, reasons));
                    break;
                case DistillAction.Merge:
                    if (string.IsNullOrWhiteSpace(decision.MergeIntoRecordId))
                    {
                        warnings.Add(new DistillWarning("merge-target-missing", decision.RecordId, "merge requires mergeIntoRecordId"));
                        continue;
                    }
                    if (assessment is null)
                    {
                        warnings.Add(new DistillWarning("missing-assessment", decision.RecordId, "merge requires assessment"));
                        continue;
                    }
                    merges.Add(new DistillMerge(decision.RecordId, decision.MergeIntoRecordId!, assessment, reasons));
                    break;
                case DistillAction.Discard:
                    if (record is not null && IsProtected(record, options))
                    {
                        warnings.Add(new DistillWarning("protected-evidence", decision.RecordId, "discard rejected: protected original/failed evidence"));
                        continue;
                    }
                    var reason = !string.IsNullOrWhiteSpace(assessment?.Reason)
                        ? assessment!.Reason
                        : string.Join(";", reasons);
                    if (string.IsNullOrWhiteSpace(reason))
                    {
                        warnings.Add(new DistillWarning("discard-reason-missing", decision.RecordId, "discard requires reason"));
                        continue;
                    }
                    discards.Add(new DistillDiscard(decision.RecordId, reason, assessment));
                    break;
                case DistillAction.Promote:
                    if (assessment is null)
                    {
                        warnings.Add(new DistillWarning("missing-assessment", decision.RecordId, "promote requires assessment"));
                        continue;
                    }
                    var promoteReason = !string.IsNullOrWhiteSpace(assessment.Reason)
                        ? assessment.Reason
                        : string.Join(";", reasons);
                    if (string.IsNullOrWhiteSpace(promoteReason))
                    {
                        warnings.Add(new DistillWarning("promote-reason-missing", decision.RecordId, "promote requires reason"));
                        continue;
                    }
                    promotions.Add(new DistillPromote(decision.RecordId, assessment.Tier, promoteReason, assessment));
                    break;
                case DistillAction.Decay:
                    var stage = decision.DecayStage ?? DecayStage.SummaryOnly;
                    if (!decision.DecayStage.HasValue)
                        warnings.Add(new DistillWarning("decay-stage-missing", decision.RecordId, "decayStage missing; summarized fallback stage applied"));
                    if (record is not null && stage == DecayStage.Purge && IsProtected(record, options))
                    {
                        warnings.Add(new DistillWarning("protected-evidence", decision.RecordId, "purge rejected: protected original/failed evidence"));
                        continue;
                    }
                    var decayReason = !string.IsNullOrWhiteSpace(assessment?.Reason)
                        ? assessment!.Reason
                        : string.Join(";", reasons);
                    if (string.IsNullOrWhiteSpace(decayReason))
                    {
                        warnings.Add(new DistillWarning("decay-reason-missing", decision.RecordId, "decay requires reason"));
                        continue;
                    }
                    decays.Add(new DistillDecay(decision.RecordId, stage, decayReason, assessment));
                    break;
                default:
                    warnings.Add(new DistillWarning("invalid-action", decision.RecordId, "unknown action"));
                    continue;
            }
            usedTokens += tokens;
        }

        var digest = ComputeDigest(keeps, merges, discards, promotions, decays, warnings);
        return new DistillPlan(keeps, merges, discards, promotions, decays, warnings, digest, budgetExhausted);
    }

    private static bool IsProtected(DistillRecord record, DistillPlannerOptions options)
    {
        if (options.ProtectedKinds is not null && options.ProtectedKinds.Contains(record.Kind))
            return true;
        if (record.Attributes is not null &&
            record.Attributes.TryGetValue("protected", out var protectedText) &&
            string.Equals(protectedText, "true", StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(record.Verification, "failed", StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeDigest(
        IReadOnlyList<DistillKeep> keeps,
        IReadOnlyList<DistillMerge> merges,
        IReadOnlyList<DistillDiscard> discards,
        IReadOnlyList<DistillPromote> promotions,
        IReadOnlyList<DistillDecay> decays,
        IReadOnlyList<DistillWarning> warnings)
    {
        var builder = new StringBuilder();
        foreach (var item in keeps)
            builder.Append("keep|").Append(item.RecordId).Append('|').Append(AssessmentText(item.Assessment)).Append('|')
                .Append(string.Join(",", item.Reasons ?? Array.Empty<string>())).Append('\n');
        foreach (var item in merges)
            builder.Append("merge|").Append(item.RecordId).Append('|').Append(item.MergeIntoRecordId).Append('|')
                .Append(AssessmentText(item.Assessment)).Append('|')
                .Append(string.Join(",", item.Reasons ?? Array.Empty<string>())).Append('\n');
        foreach (var item in discards)
            builder.Append("discard|").Append(item.RecordId).Append('|').Append(item.Reason).Append('\n');
        foreach (var item in promotions)
            builder.Append("promote|").Append(item.RecordId).Append('|').Append(item.Tier).Append('|')
                .Append(item.Reason).Append('|').Append(AssessmentText(item.Assessment)).Append('\n');
        foreach (var item in decays)
            builder.Append("decay|").Append(item.RecordId).Append('|').Append(item.Stage).Append('|')
                .Append(item.Reason).Append('\n');
        foreach (var warning in warnings)
            builder.Append("warning|").Append(warning.Code).Append('|').Append(warning.RecordId ?? string.Empty)
                .Append('|').Append(warning.Message).Append('\n');
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string AssessmentText(ValueAssessment? assessment)
    {
        if (assessment is null) return string.Empty;
        return string.Join(";", new[]
        {
            assessment.Class.ToString(),
            assessment.Tier.ToString(),
            assessment.Score.ToString("R", CultureInfo.InvariantCulture),
            assessment.Reason,
            assessment.PolicyVersion,
            string.Join(",", assessment.QualityFlags ?? Array.Empty<string>()),
        });
    }
}
