using System;
using System.Collections.Generic;

namespace Plate.Distill;

public sealed record PromptSpec(
    string PromptId,
    string PromptVersion,
    string SystemPrompt,
    string UserTemplate,
    string OutputSchemaJson,
    string ModelHint);

public sealed record DistillPromptContext(
    bool IsFresh,
    bool HasSourceDigest,
    int ReuseCount = 0,
    int SuccessDelta = 0,
    int FailureDelta = 0,
    IReadOnlyDictionary<string, string>? ExtraSignals = null,
    ValuePolicy? ValuePolicy = null,
    ImprovementRubric? Rubric = null,
    DecayPolicy? DecayPolicy = null);

public sealed record DistillPromptRequest(
    IReadOnlyList<DistillRecord> Records,
    DistillPromptContext Context,
    DistillPolicy Policy,
    ImprovementRubric? Rubric = null);
