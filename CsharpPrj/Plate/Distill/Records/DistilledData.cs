using System.Collections.Generic;

namespace Plate.Distill;

/// <summary>学生/新数据（宿主经 DeepSeek API 加工后的结构化产物）。</summary>
public sealed record DistilledData(
    string DataId,
    string TeacherRecordId,
    string TeacherDigest,
    string Content,
    IReadOnlyDictionary<string, string>? StructuredFields,
    string? Summary,
    IReadOnlyList<string> EvidenceRefs,
    double Confidence,
    string Model,
    string ModelVersion,
    string PromptVersion,
    string PolicyVersion,
    int TokensIn,
    int TokensOut);
