using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Plate.Distill;

/// <summary>蒸馏 LLM 调用结果（原始返回 + 模型/响应摘要 provenance）；框架不联网、由宿主端口实现。</summary>
public sealed record DistillCompletion(
    PromptSpec Prompt,
    string Model,
    string ModelVersion,
    string? Content,
    string? Error,
    string ResponseDigest,
    int? InputTokens = null,
    int? OutputTokens = null,
    int? CacheReadTokens = null,
    long ElapsedMs = 0)
{
    public bool IsSuccess => Error is null && !string.IsNullOrWhiteSpace(Content);
}

/// <summary>DeepSeek/OpenAI 兼容 LLM 蒸馏端口：输入 PromptSpec，返回原始输出与模型版本。</summary>
public interface IDeepSeekDistiller
{
    string Model { get; }

    string ModelVersion { get; }

    DistillCompletion Complete(PromptSpec prompt, CancellationToken cancellationToken = default);
}

/// <summary>结构化输出契约校验端口：只判输出是否可消费，不判语义对错。</summary>
public interface IStructuredOutputValidator
{
    OutputContractResult Validate(string content, string? expectedPolicyVersion = null);
}

/// <summary>默认结构化输出校验实现：委托 Plate.Distill 既有 OutputContractValidator（单一实现）。</summary>
public sealed class ContractStructuredOutputValidator : IStructuredOutputValidator
{
    public OutputContractResult Validate(string content, string? expectedPolicyVersion = null)
        => OutputContractValidator.Validate(content, expectedPolicyVersion);
}

/// <summary>蒸馏决策缓存条目（内容寻址键 → 原始响应与 provenance）。</summary>
public sealed record DistillCacheEntry(
    string CacheKey,
    string Content,
    string Model,
    string ModelVersion,
    string PromptId,
    string PromptVersion,
    string ParamsDigest,
    string ResponseDigest);

/// <summary>决策缓存端口：按 DistillCacheKey.Compute() 复用已有 LLM 响应，避免重复 API 调用。</summary>
public interface IDistillCache
{
    bool TryGet(string cacheKey, out DistillCacheEntry entry);

    void Put(DistillCacheEntry entry);
}

/// <summary>蒸馏落库记录（学生数据 + 原始引用 + provenance）；原始数据保留只引用。</summary>
public sealed record DistilledDataRecord(
    string DistillId,
    string RecordId,
    string SourceKind,
    string? SourceRef,
    string? SourceDigest,
    string RecordDigest,
    string Action,
    string ValueClass,
    string ValueTier,
    double ValueScore,
    string ValueReason,
    IReadOnlyList<string> QualityFlags,
    string PolicyVersion,
    string Model,
    string ModelVersion,
    string PromptId,
    string PromptVersion,
    string? ResponseDigest,
    string PayloadJson,
    string Status,
    DateTimeOffset CreatedAtUtc);

/// <summary>学生数据落库端口（宿主实现）；查询按来源/摘要有界返回。</summary>
public interface IDistilledDataStore
{
    void Save(DistilledDataRecord record);

    /// <summary>源摘要变更重蒸后，把同来源旧摘要的行标记为 superseded（保留原始证据）。</summary>
    void Supersede(string sourceKind, string? sourceRef, string? currentSourceDigest);

    IReadOnlyList<DistilledDataRecord> List(
        string? sourceKind = null,
        string? sourceRef = null,
        int limit = 50);
}

public static class DistillDigests
{
    public static string Sha256(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty))).ToLowerInvariant();

    public static string ResponseDigest(string? content)
        => string.IsNullOrWhiteSpace(content) ? string.Empty : Sha256(content!);
}
