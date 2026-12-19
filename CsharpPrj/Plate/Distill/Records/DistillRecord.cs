using System;
using System.Collections.Generic;

namespace Plate.Distill;

/// <summary>教师/原始数据统一模型：宿主适配后的有界记录，不携带大 payload 正文。</summary>
public sealed record DistillRecord(
    string RecordId,
    string Kind,
    string SourceKind,
    string? SourceRef,
    string? ContentDigest,
    string? SourceDigest,
    string? Path,
    string? Range,
    string? Summary,
    int TokenEstimate,
    double Confidence,
    string Verification,
    bool Changed,
    IReadOnlyList<string> EvidenceRefs,
    IReadOnlyList<string> Tags,
    DateTimeOffset? ObservedAtUtc,
    IReadOnlyDictionary<string, string>? Attributes)
{
    public DistillRecord(
        string recordId,
        string kind,
        string? contentDigest = null,
        string? sourceDigest = null,
        string? summary = null,
        int tokenEstimate = 0,
        double confidence = 0d,
        string verification = "unverified",
        bool changed = false,
        IReadOnlyList<string>? evidenceRefs = null,
        IReadOnlyList<string>? tags = null,
        DateTimeOffset? observedAtUtc = null)
        : this(
            recordId, kind, string.Empty, null, contentDigest, sourceDigest, null, null, summary,
            tokenEstimate, confidence, verification, changed,
            evidenceRefs ?? Array.Empty<string>(), tags ?? Array.Empty<string>(), observedAtUtc, null)
    {
    }

    /// <summary>真实内容片段（由宿主 AssetContentResolver 读取并预算裁剪）；空则仅使用 Summary。</summary>
    public string? Content { get; init; }

    public bool ContentTruncated { get; init; }

    public string? ContentSource { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RecordId)) throw new ArgumentException("distill-record-id-empty");
        if (string.IsNullOrWhiteSpace(Kind)) throw new ArgumentException("distill-record-kind-empty");
        if (TokenEstimate < 0) throw new ArgumentOutOfRangeException(nameof(TokenEstimate));
        if (double.IsNaN(Confidence) || double.IsInfinity(Confidence)) throw new ArgumentOutOfRangeException(nameof(Confidence));
        if (Confidence < 0d || Confidence > 1d) throw new ArgumentOutOfRangeException(nameof(Confidence), "confidence must be in [0,1]");
    }
}

public sealed record DistillCandidate(
    DistillRecord Record,
    bool IsDerived,
    ValueAssessment? Assessment = null);

/// <summary>通用受控 Kind 词表（消费方可在规则表中使用自有 Kind；本词表只提供层/形态中性名）。</summary>
public static class DistillKinds
{
    public const string Record = "record";
    public const string Fact = "fact";
    public const string Pattern = "pattern";
    public const string Output = "output";
}
