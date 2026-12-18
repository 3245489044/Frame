using System;
using System.Collections.Generic;
using System.Linq;

namespace Plate.Distill;

public sealed record DecisionProvenance(
    string Model,
    string ModelVersion,
    string PromptId,
    string PromptVersion,
    string PolicyVersion,
    string? ResponseDigest = null);

public sealed record RecordedDecision(
    DistillDecision Decision,
    DecisionProvenance Provenance);

/// <summary>决策落账：原样保留 LLM 裁决并绑定 model/prompt/policy/digest provenance，不改写不覆盖。</summary>
public static class DistillDecisionRecorder
{
    public static RecordedDecision Record(DistillDecision decision, DecisionProvenance provenance)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ValidateProvenance(provenance);
        return new RecordedDecision(decision, provenance);
    }

    public static IReadOnlyList<RecordedDecision> RecordAll(
        IEnumerable<DistillDecision> decisions, DecisionProvenance provenance)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ValidateProvenance(provenance);
        return decisions.Where(d => d is not null).Select(d => new RecordedDecision(d, provenance)).ToList();
    }

    private static void ValidateProvenance(DecisionProvenance provenance)
    {
        if (provenance is null) throw new ArgumentNullException(nameof(provenance));
        if (string.IsNullOrWhiteSpace(provenance.Model)) throw new ArgumentException("provenance-model-empty", nameof(provenance));
        if (string.IsNullOrWhiteSpace(provenance.ModelVersion)) throw new ArgumentException("provenance-model-version-empty", nameof(provenance));
        if (string.IsNullOrWhiteSpace(provenance.PromptId)) throw new ArgumentException("provenance-prompt-id-empty", nameof(provenance));
        if (string.IsNullOrWhiteSpace(provenance.PromptVersion)) throw new ArgumentException("provenance-prompt-version-empty", nameof(provenance));
        if (string.IsNullOrWhiteSpace(provenance.PolicyVersion)) throw new ArgumentException("provenance-policy-version-empty", nameof(provenance));
    }
}
