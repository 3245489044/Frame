using System.Collections.Generic;

namespace Plate.Distill;

/// <summary>学生优于教师的判定口径：硬性要求 + 质量增量维度均由 LLM 按提示词执行。</summary>
public sealed record ImprovementRubric(
    string PolicyVersion,
    IReadOnlyList<string> Gates,
    IReadOnlyDictionary<string, string> Dimensions);

/// <summary>LLM 的“学生是否严格优于教师”判定；框架只记录，不重算。</summary>
public sealed record ImprovementVerdict(
    bool Improved,
    double Score,
    IReadOnlyDictionary<string, double> Dimensions,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> EvidenceRefs);
