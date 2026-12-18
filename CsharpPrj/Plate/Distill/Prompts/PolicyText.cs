using System.Collections.Generic;

namespace Plate.Distill;

/// <summary>提示词基础方向与输出契约（由宿主配置版本化文本，框架只渲染）。</summary>
public sealed record DistillPolicy(
    string PolicyVersion,
    string Direction,
    IReadOnlyList<string> Layers,
    string OutputSchemaJson,
    string? PromptTemplateId = null);

/// <summary>价值判据数据（写入提示词由 LLM 执行；框架不执行代码内评分/判定）。</summary>
public sealed record ValuePolicy(
    string PolicyVersion,
    IReadOnlyList<ValueRule> Rules,
    double PromoteThreshold = 0.6);

public sealed record ValueRule(
    string Kind,
    ValueTier MinTier,
    bool DeterministicProduct,
    double Weight,
    bool RequireSourceDigest,
    bool RequireEvidenceRefs,
    bool RequireVerificationWhenChanged,
    double MinConfidence,
    int MinSubstantiveChars,
    DecayStage DefaultDecayStage,
    RetentionWindow Retention);
