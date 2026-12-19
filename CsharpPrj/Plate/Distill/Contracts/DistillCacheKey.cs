using System;
using System.Linq;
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
    string ParamsDigest,
    string PromptDigest = "",
    string ContextDigest = "")
{
    public static DistillCacheKey Create(
        string recordDigest,
        PromptSpec spec,
        string model,
        string modelVersion,
        string? paramsDigest = null,
        DistillPromptContext? context = null)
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
            string.IsNullOrWhiteSpace(paramsDigest) ? string.Empty : paramsDigest!.Trim(),
            ComputePromptDigest(spec),
            ComputeContextDigest(context));
    }

    public static string ComputePromptDigest(PromptSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var text = string.Join("\u001f", spec.SystemPrompt ?? string.Empty, spec.UserTemplate ?? string.Empty,
            spec.OutputSchemaJson ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public static string ComputeContextDigest(DistillPromptContext? context)
    {
        if (context is null) return string.Empty;
        var extras = context.ExtraSignals is null
            ? string.Empty
            : string.Join(",", context.ExtraSignals.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + p.Value));
        var text = string.Join("\u001f",
            context.IsFresh ? "1" : "0",
            context.HasSourceDigest ? "1" : "0",
            context.ReuseCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            context.SuccessDelta.ToString(System.Globalization.CultureInfo.InvariantCulture),
            context.FailureDelta.ToString(System.Globalization.CultureInfo.InvariantCulture),
            extras);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public string Compute()
    {
        if (string.IsNullOrWhiteSpace(RecordDigest)) throw new InvalidOperationException("distill-cache-record-digest-empty");
        if (string.IsNullOrWhiteSpace(PromptVersion)) throw new InvalidOperationException("distill-cache-prompt-version-empty");
        if (string.IsNullOrWhiteSpace(ModelVersion)) throw new InvalidOperationException("distill-cache-model-version-empty");
        var payload = string.Join("\u001f", RecordDigest, PromptId ?? string.Empty, PromptVersion,
            Model ?? string.Empty, ModelVersion, ParamsDigest ?? string.Empty,
            PromptDigest ?? string.Empty, ContextDigest ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
