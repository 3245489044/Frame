using System;
using System.Security.Cryptography;
using System.Text;

namespace Plate.Distill;

/// <summary>
/// 蒸馏决策缓存键：内容寻址 (record_digest, prompt_version, model_version, params_digest)。
/// 同输入 + 同提示词/模型/参数版本 ⇒ 同键，宿主据此复用决策避免重复 API 调用。
/// </summary>
public sealed record DistillCacheKey(
    string RecordDigest,
    string PromptId,
    string PromptVersion,
    string Model,
    string ModelVersion,
    string ParamsDigest)
{
    public static DistillCacheKey Create(
        string recordDigest,
        PromptSpec spec,
        string model,
        string modelVersion,
        string? paramsDigest = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(recordDigest)) throw new ArgumentException("distill-cache-record-digest-empty", nameof(recordDigest));
        if (string.IsNullOrWhiteSpace(spec.PromptId)) throw new ArgumentException("distill-cache-prompt-id-empty", nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.PromptVersion)) throw new ArgumentException("distill-cache-prompt-version-empty", nameof(spec));
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("distill-cache-model-empty", nameof(model));
        if (string.IsNullOrWhiteSpace(modelVersion)) throw new ArgumentException("distill-cache-model-version-empty", nameof(modelVersion));
        return new DistillCacheKey(
            recordDigest.Trim(),
            spec.PromptId,
            spec.PromptVersion,
            model.Trim(),
            modelVersion.Trim(),
            string.IsNullOrWhiteSpace(paramsDigest) ? string.Empty : paramsDigest!.Trim());
    }

    public string Compute()
    {
        if (string.IsNullOrWhiteSpace(RecordDigest)) throw new InvalidOperationException("distill-cache-record-digest-empty");
        if (string.IsNullOrWhiteSpace(PromptVersion)) throw new InvalidOperationException("distill-cache-prompt-version-empty");
        if (string.IsNullOrWhiteSpace(ModelVersion)) throw new InvalidOperationException("distill-cache-model-version-empty");
        var payload = string.Join("\u001f", RecordDigest, PromptId ?? string.Empty, PromptVersion,
            Model ?? string.Empty, ModelVersion, ParamsDigest ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
