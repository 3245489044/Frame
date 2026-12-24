using System.Diagnostics;
using System.Globalization;
using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>价值判定预算：限制候选数、批次数与墙钟时长；所有消耗点在此单源扣减。</summary>
public sealed class ValueAssessmentBudget
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly int _maxCalls;
    private readonly int _maxDurationMs;
    private readonly int _maxCandidates;

    public int Calls { get; private set; }
    public int Candidates { get; private set; }

    public ValueAssessmentBudget(int maxCalls = 0, int maxDurationMs = 0, int batchSize = 20)
    {
        _maxCalls = Math.Max(0, maxCalls);
        _maxDurationMs = Math.Max(0, maxDurationMs);
        _maxCandidates = _maxCalls > 0 ? _maxCalls * Math.Max(1, batchSize) : int.MaxValue;
    }

    public bool TryConsumeCandidate()
    {
        if (Candidates >= _maxCandidates) return false;
        if (_maxDurationMs > 0 && _watch.ElapsedMilliseconds >= _maxDurationMs) return false;
        Candidates++;
        return true;
    }

    public bool TryConsumeBatch()
    {
        if (_maxCalls > 0 && Calls >= _maxCalls) return false;
        if (_maxDurationMs > 0 && _watch.ElapsedMilliseconds >= _maxDurationMs) return false;
        Calls++;
        return true;
    }
}

public sealed record ValueAssessmentBatchResult(
    IReadOnlyList<ValueAssessment?> Assessments,
    bool BatchFailed,
    string FailureReason,
    int MissingItems,
    int RecoveredItems,
    IReadOnlyList<string> SingleErrors);

/// <summary>
/// 价值判定批量调用协调：整批失败/缺漏时按条回退，异常与缺失数显式返回给宿主记账与告警；
/// 不吞失败，不做隐式评分，不依赖具体 LLM 实现。
/// </summary>
public static class ValueAssessmentBatchRunner
{
    public static ValueAssessmentBatchResult Assess(
        IReadOnlyList<AssetValueFacts> facts,
        Func<IReadOnlyList<AssetValueFacts>, IReadOnlyList<ValueAssessment?>> assessBatch,
        Func<AssetValueFacts, ValueAssessment?> assessSingle)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(assessBatch);
        ArgumentNullException.ThrowIfNull(assessSingle);
        var singleErrors = new List<string>();
        if (facts.Count == 0)
            return new ValueAssessmentBatchResult(Array.Empty<ValueAssessment?>(), false, string.Empty, 0, 0, singleErrors);

        ValueAssessment?[] result;
        try
        {
            var batch = assessBatch(facts);
            if (batch is not null && batch.Count == facts.Count)
            {
                result = new ValueAssessment?[batch.Count];
                var missing = 0;
                var recovered = 0;
                for (var i = 0; i < batch.Count; i++)
                {
                    if (batch[i] is not null)
                    {
                        result[i] = batch[i];
                        continue;
                    }
                    result[i] = TrySingle(assessSingle, facts[i], singleErrors);
                    if (result[i] is null) missing++;
                    else recovered++;
                }
                return new ValueAssessmentBatchResult(result, false, string.Empty, missing, recovered, singleErrors);
            }
            var reason = "mismatch";
            result = new ValueAssessment?[facts.Count];
            var recoveredCount = 0;
            for (var i = 0; i < facts.Count; i++)
            {
                result[i] = TrySingle(assessSingle, facts[i], singleErrors);
                if (result[i] is not null) recoveredCount++;
            }
            return new ValueAssessmentBatchResult(result, true, reason, 0, recoveredCount, singleErrors);
        }
        catch (Exception ex)
        {
            var reason = ClassifyFailure(ex.Message);
            result = new ValueAssessment?[facts.Count];
            var recoveredCount = 0;
            for (var i = 0; i < facts.Count; i++)
            {
                result[i] = TrySingle(assessSingle, facts[i], singleErrors);
                if (result[i] is not null) recoveredCount++;
            }
            return new ValueAssessmentBatchResult(result, true, reason, 0, recoveredCount, singleErrors);
        }
    }

    public static string ClassifyFailure(string? message)
    {
        var text = (message ?? string.Empty).ToLowerInvariant();
        if (text.Contains("llm-failed", StringComparison.Ordinal) || text.Contains("timeout", StringComparison.Ordinal)
            || text.Contains("llm", StringComparison.Ordinal)) return "llm";
        if (text.Contains("contract", StringComparison.Ordinal) || text.Contains("invalid", StringComparison.Ordinal))
            return "contract";
        if (text.Contains("prompt", StringComparison.Ordinal)) return "prompt";
        return "exception";
    }

    public static IEnumerable<(TItem Item, ValueAssessment Assessment)> SelectAccepted<TItem>(
        IReadOnlyList<TItem> items,
        Func<TItem, AssetValueFacts> factsSelector,
        Func<IReadOnlyList<AssetValueFacts>, IReadOnlyList<ValueAssessment?>> assessChunk,
        ValueAssessmentBudget budget,
        int batchSize = 20,
        Func<ValueAssessment, bool>? accept = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(factsSelector);
        ArgumentNullException.ThrowIfNull(assessChunk);
        ArgumentNullException.ThrowIfNull(budget);
        var size = Math.Max(1, batchSize);
        for (var offset = 0; offset < items.Count; offset += size)
        {
            if (!budget.TryConsumeBatch()) break;
            var chunk = items.Skip(offset).Take(size).ToList();
            var facts = chunk.Select(factsSelector).ToList();
            var assessments = assessChunk(facts);
            for (var i = 0; i < chunk.Count && i < assessments.Count; i++)
            {
                var assessment = assessments[i];
                if (assessment is null) continue;
                if (accept is not null && !accept(assessment)) continue;
                yield return (chunk[i], assessment);
            }
        }
    }

    private static ValueAssessment? TrySingle(
        Func<AssetValueFacts, ValueAssessment?> assessSingle,
        AssetValueFacts facts,
        List<string> errors)
    {
        try
        {
            return assessSingle(facts);
        }
        catch (Exception ex)
        {
            errors.Add(ex.GetType().Name);
            return null;
        }
    }
}

/// <summary>资产价值字段的通用投影口径：置信度与验证等级由价值判定统一折算，宿主不再各写一份。</summary>
public static class AssetValueProjection
{
    public static double ConfidenceFromScore(double score) => Math.Clamp(score / 100d, 0d, 1d);

    public static string VerificationFromTier(ValueTier? tier)
        => tier switch
        {
            ValueTier.Verified or ValueTier.Curated => "verified",
            ValueTier.Observed => "observed",
            _ => "candidate",
        };
}

/// <summary>资产价值事实的规范化签名/摘要：同事实必同键，供提示词缓存与判定缓存共用。</summary>
public static class AssetValueSignature
{
    public static string Canonical(AssetValueFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var tags = string.Join(",", (facts.Tags ?? Array.Empty<string>())
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase));
        return string.Join("|",
            facts.AssetId,
            facts.Kind,
            facts.Summary ?? string.Empty,
            facts.Path ?? string.Empty,
            facts.Verification ?? string.Empty,
            facts.Changed ? "1" : "0",
            facts.HasSourceDigest ? "1" : "0",
            facts.HasEvidenceRefs ? "1" : "0",
            facts.IsDerived ? "1" : "0",
            facts.Confidence.ToString("R", CultureInfo.InvariantCulture),
            facts.ReuseCount.ToString(CultureInfo.InvariantCulture),
            facts.SuccessDelta.ToString(CultureInfo.InvariantCulture),
            facts.FailureDelta.ToString(CultureInfo.InvariantCulture),
            tags);
    }

    public static string Hex(AssetValueFacts facts) => ContentDigest.ComputeUtf8(Canonical(facts)).Hex;

    public static string Prefixed(AssetValueFacts facts) => ContentDigest.ComputeUtf8(Canonical(facts)).ToString();
}

/// <summary>资产价值提示词上下文聚合：由批量事实汇总单一 DistillPromptContext。</summary>
public static class AssetValuePromptContextFactory
{
    public static DistillPromptContext Build(IReadOnlyList<AssetValueFacts> facts, ValuePolicy valuePolicy)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(valuePolicy);
        if (facts.Count == 0) throw new ArgumentException("asset-value-facts-empty", nameof(facts));
        var first = facts[0];
        return new DistillPromptContext(
            IsFresh: facts.All(f => f.IsFresh),
            HasSourceDigest: facts.Any(f => f.HasSourceDigest),
            ReuseCount: facts.Max(f => f.ReuseCount),
            SuccessDelta: facts.Sum(f => f.SuccessDelta),
            FailureDelta: facts.Sum(f => f.FailureDelta),
            ValuePolicy: valuePolicy,
            ExtraSignals: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["kind"] = first.Kind,
                ["verification"] = first.Verification,
                ["changed"] = first.Changed ? "true" : "false",
                ["isDerived"] = first.IsDerived ? "true" : "false",
            });
    }
}
