using System.Collections.Generic;

namespace Plate.Distill;

public enum DistillAction
{
    Keep = 0,
    Merge = 1,
    Discard = 2,
    Promote = 3,
    Decay = 4,
}

/// <summary>LLM 输出的蒸馏决策：动作、价值判断、改进判定与证据引用（权威裁决，框架不改写）。</summary>
public sealed record DistillDecision(
    string RecordId,
    DistillAction Action,
    ValueAssessment Assessment,
    DistilledData? Distilled,
    string? MergeIntoRecordId,
    ImprovementVerdict? Improvement,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string>? EvidenceRefs = null,
    DecayStage? DecayStage = null);
