using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

public enum AssetPromotionTarget
{
    None = 0,
    Task = 1,
    Object = 2,
    Module = 3,
    Project = 4,
}

/// <summary>晋升相关的机械事实（运行状态与作用域）；价值判断只来自 LLM 返回的 ValueAssessment。</summary>
public sealed record AssetPromotionFacts(
    RunStatus RunStatus,
    bool HasModuleScope,
    bool HasObjectScope);

public sealed record AssetPromotionDecision(
    AssetPromotionTarget Target,
    ContextAssetVisibility Visibility,
    ContextAssetStatus Status,
    string Reason);

/// <summary>资产价值判定输入事实（宿主适配为 DistillRecord 后交给 LLM）。</summary>
public sealed record AssetValueFacts(
    string AssetId,
    string Kind,
    string? Summary,
    string? Path,
    string Verification,
    bool Changed,
    bool HasSourceDigest,
    bool HasEvidenceRefs,
    bool IsDerived,
    double Confidence,
    int ReuseCount,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyDictionary<string, string>? Attributes = null,
    bool IsFresh = true,
    int SuccessDelta = 0,
    int FailureDelta = 0)
{
    public DistillRecord ToDistillRecord()
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Attributes is not null)
            foreach (var pair in Attributes) attributes[pair.Key] = pair.Value;
        if (HasSourceDigest) attributes["hasSourceDigest"] = "true";
        if (HasEvidenceRefs) attributes["hasEvidenceRefs"] = "true";
        if (IsDerived) attributes["isDerived"] = "true";
        if (!string.IsNullOrWhiteSpace(Path)) attributes["path"] = Path!;
        return new DistillRecord(
            AssetId,
            string.IsNullOrWhiteSpace(Kind) ? DistillKinds.Record : Kind,
            "asset",
            null,
            null,
            HasSourceDigest ? "present" : null,
            Path,
            null,
            Summary,
            EstimateTokens(Summary, Path),
            Math.Clamp(Confidence, 0d, 1d),
            string.IsNullOrWhiteSpace(Verification) ? "unverified" : Verification,
            Changed,
            HasEvidenceRefs ? new[] { "asset:" + AssetId } : Array.Empty<string>(),
            Tags ?? Array.Empty<string>(),
            null,
            attributes.Count == 0 ? null : attributes);
    }

    private static int EstimateTokens(string? summary, string? path)
    {
        var chars = (summary?.Length ?? 0) + (path?.Length ?? 0);
        return chars <= 0 ? 0 : Math.Max(1, chars / 4);
    }
}

/// <summary>把资产价值事实渲染为 Distill 提示词（只构建提示词，不评判语义）。</summary>
public static class AssetValuePromptFactory
{
    public static IReadOnlyList<PromptSpec> Build(
        IReadOnlyList<AssetValueFacts> facts,
        DistillPromptContext context,
        DistillPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var records = new List<DistillRecord>(facts.Count);
        foreach (var item in facts)
        {
            if (item is not null) records.Add(item.ToDistillRecord());
        }
        return new DistillPromptBuilder().Build(records, context, policy);
    }
}

/// <summary>
/// 资产晋升映射：价值分类/层级/分数由 LLM 返回的 ValueAssessment 决定；本类只做运行状态与作用域的机械映射，
/// 不保留任何代码内价值评分或置信度门槛。
/// </summary>
public static class AssetPromotionPlanner
{
    public static AssetPromotionDecision Decide(AssetPromotionFacts facts, ValueAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(assessment);
        var reason = string.IsNullOrWhiteSpace(assessment.Reason) ? assessment.Class.ToString() : assessment.Reason;

        if (facts.RunStatus is RunStatus.Failed or RunStatus.Canceled)
            return new AssetPromotionDecision(AssetPromotionTarget.None, ContextAssetVisibility.Task, ContextAssetStatus.Stale, "run-not-succeeded");
        if (facts.RunStatus == RunStatus.Partial)
            return new AssetPromotionDecision(AssetPromotionTarget.Task, ContextAssetVisibility.Task, ContextAssetStatus.Active, reason);
        if (assessment.Class != ValueClass.Valuable)
            return new AssetPromotionDecision(AssetPromotionTarget.None, ContextAssetVisibility.Task, ContextAssetStatus.Stale, reason);

        switch (assessment.Tier)
        {
            case ValueTier.Verified:
            case ValueTier.Curated:
                if (facts.HasObjectScope)
                    return new AssetPromotionDecision(AssetPromotionTarget.Object, ContextAssetVisibility.Object, ContextAssetStatus.Active, reason);
                if (facts.HasModuleScope)
                    return new AssetPromotionDecision(AssetPromotionTarget.Module, ContextAssetVisibility.Module, ContextAssetStatus.Active, reason);
                return new AssetPromotionDecision(AssetPromotionTarget.Project, ContextAssetVisibility.Project, ContextAssetStatus.Active, reason);
            case ValueTier.Observed:
            case ValueTier.Derived:
                return new AssetPromotionDecision(AssetPromotionTarget.Task, ContextAssetVisibility.Task, ContextAssetStatus.Active, reason);
            default:
                return new AssetPromotionDecision(AssetPromotionTarget.None, ContextAssetVisibility.Task, ContextAssetStatus.Stale, reason);
        }
    }
}
