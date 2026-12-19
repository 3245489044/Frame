using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>资产检索计划：把作用域、路径、关键词、标签、类型与预算统一成可解释查询模型。</summary>
public sealed record AssetQueryPlan
{
    public required string TaskKey { get; init; }
    public BaseScopeKey? Scope { get; init; }
    public string? Pack { get; init; }
    public string? FormId { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Kinds { get; init; } = Array.Empty<string>();
    public bool IncludeShared { get; init; } = true;
    public bool IncludeTaskPrivate { get; init; } = true;
    public bool RequireFresh { get; init; }
    public int MaxAssets { get; init; } = 20;
    public int MaxChars { get; init; } = 6000;
    public string? WorkspaceRoot { get; init; }
    /// <summary>candidate 资产配额（绝对上限，默认 2）与比例上限（默认 0.2）。</summary>
    public int MaxCandidateAssets { get; init; } = 2;
    public double MaxCandidateRatio { get; init; } = 0.2d;
    /// <summary>candidate 状态降权系数（默认 0.7）与低置信隔离下限（默认 0.2）。</summary>
    public double CandidateScoreFactor { get; init; } = 0.7d;
    public double QuarantineBelowConfidence { get; init; } = 0.2d;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TaskKey)) throw new ArgumentException("asset-query-task-key-empty");
        if (MaxAssets <= 0) throw new ArgumentOutOfRangeException(nameof(MaxAssets));
        if (MaxChars <= 0) throw new ArgumentOutOfRangeException(nameof(MaxChars));
    }
}

/// <summary>资产候选（宿主从索引读取后投影，供内核统一评分/过滤）。</summary>
public sealed record AssetCandidate
{
    public required string AssetId { get; init; }
    public required string Kind { get; init; }
    public string? Path { get; init; }
    public string? Summary { get; init; }
    public string? ContentDigest { get; init; }
    public string? SourceDigest { get; init; }
    public string Verification { get; init; } = "unverified";
    public ContextAssetVisibility Visibility { get; init; } = ContextAssetVisibility.Task;
    public BaseScopeRef? Scope { get; init; }
    public string? ModuleKey { get; init; }
    public string? Pack { get; init; }
    public string? FormId { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public string? CreatedByTaskKey { get; init; }
    public DateTimeOffset? ObservedAtUtc { get; init; }
    public int ReuseCount { get; init; }
    public double Confidence { get; init; } = 1.0;
    public int TokenEstimate { get; init; }
    public AssetFreshnessState Freshness { get; init; } = AssetFreshnessState.Unknown;
    public ValueAssessment? ValueAssessment { get; init; }
    public string Status { get; init; } = "active";
    public string? Origin { get; init; }
    public bool ConflictFlag { get; init; }
    public bool EvidenceResolved { get; init; } = true;
}

public sealed record AssetScoreDecision(
    bool Eligible,
    double Score,
    string Reason,
    string? DropReason = null);

/// <summary>通用资产检索评分/过滤：默认拒绝不可见、不新鲜、类型不符的候选；命中维度写入 Reason。</summary>
public static class AssetQueryEvaluator
{
    public static AssetScoreDecision Evaluate(
        AssetCandidate candidate,
        AssetQueryPlan plan,
        string? queryTaskKey = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();

        var taskKey = string.IsNullOrWhiteSpace(queryTaskKey) ? plan.TaskKey : queryTaskKey!;
        var visibilityName = ContextAssetVisibilityPolicy.ToStorageString(candidate.Visibility);
        if (!ContextAssetVisibilityPolicy.IsVisible(candidate.Visibility, candidate.Scope, candidate.CreatedByTaskKey, taskKey, plan.Scope))
            return new AssetScoreDecision(false, 0, string.Empty, "visibility");
        if (candidate.Visibility == ContextAssetVisibility.Task && !plan.IncludeTaskPrivate)
            return new AssetScoreDecision(false, 0, string.Empty, "task-private-excluded");
        if (!plan.IncludeShared && candidate.Visibility != ContextAssetVisibility.Task
            && candidate.Visibility != ContextAssetVisibility.Global)
            return new AssetScoreDecision(false, 0, string.Empty, "shared-excluded");
        if (plan.RequireFresh && candidate.Freshness != AssetFreshnessState.Fresh)
            return new AssetScoreDecision(false, 0, string.Empty, "not-fresh");
        if (plan.Kinds.Count > 0 && !plan.Kinds.Contains(candidate.Kind, StringComparer.OrdinalIgnoreCase))
            return new AssetScoreDecision(false, 0, string.Empty, "kind-filtered");

        // 状态感知：quarantined/superseded/stale/archived 与冲突项永不进入检索。
        var status = string.IsNullOrWhiteSpace(candidate.Status) ? "active" : candidate.Status.Trim().ToLowerInvariant();
        if (status is "quarantined" or "superseded" or "stale" or "archived")
            return new AssetScoreDecision(false, 0, string.Empty, "status:" + status);
        if (candidate.ConflictFlag)
            return new AssetScoreDecision(false, 0, string.Empty, "conflict");
        var isCandidate = status == "candidate";
        if (isCandidate)
        {
            if (!candidate.EvidenceResolved)
                return new AssetScoreDecision(false, 0, string.Empty, "candidate-evidence-unresolved");
            if (candidate.Confidence < plan.QuarantineBelowConfidence)
                return new AssetScoreDecision(false, 0, string.Empty, "candidate-low-confidence");
        }

        var kinds = candidate.Kind.ToLowerInvariant();
        var assessment = candidate.ValueAssessment;
        if (assessment is { Class: ValueClass.Discarded })
        {
            return new AssetScoreDecision(false, 0, string.Empty,
                string.IsNullOrWhiteSpace(assessment.Reason) ? "value-discarded" : assessment.Reason);
        }
        var score = 0d;
        var reasons = new List<string> { "kind=" + kinds };
        if (assessment is not null)
        {
            score += (int)assessment.Tier * 12d;
            score += assessment.Score * 0.5d;
            reasons.Add("value=" + assessment.Tier + ":" +
                assessment.Score.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }

        var module = candidate.ModuleKey ?? candidate.Scope?.Key.Split('/').ElementAtOrDefault(1);
        if (!string.IsNullOrWhiteSpace(module) && !string.IsNullOrWhiteSpace(plan.Scope?.ModuleKey))
        {
            if (string.Equals(module, plan.Scope.ModuleKey, StringComparison.OrdinalIgnoreCase))
            {
                score += 50;
                reasons.Add("module");
            }
            else if (!string.Equals(module, "global", StringComparison.OrdinalIgnoreCase))
            {
                score -= 25;
            }
        }

        if (!string.IsNullOrWhiteSpace(plan.Scope?.ObjectKey) && candidate.Scope is not null
            && string.Equals(candidate.Scope.Key, BaseScopeRef.Object(plan.Scope.ProjectKey, plan.Scope.ModuleKey!, plan.Scope.ObjectKey!).Key,
                StringComparison.OrdinalIgnoreCase))
        {
            score += 20;
            reasons.Add("object");
        }

        if (!string.IsNullOrWhiteSpace(plan.Pack) && string.Equals(plan.Pack, candidate.Pack, StringComparison.OrdinalIgnoreCase))
        {
            score += 32;
            reasons.Add("pack");
        }
        if (!string.IsNullOrWhiteSpace(plan.FormId) && string.Equals(plan.FormId, candidate.FormId, StringComparison.OrdinalIgnoreCase))
        {
            score += 32;
            reasons.Add("form");
        }

        var overlap = candidate.Tags.Intersect(plan.Tags, StringComparer.OrdinalIgnoreCase).Count();
        if (overlap > 0)
        {
            score += 12 * overlap;
            reasons.Add("tags=" + overlap);
        }

        var candidatePath = CanonicalAssetPath.Normalize(candidate.Path, plan.WorkspaceRoot);
        if (candidatePath.Length > 0)
        {
            foreach (var rawPath in plan.Paths)
            {
                var queryPath = CanonicalAssetPath.Normalize(rawPath, plan.WorkspaceRoot);
                if (queryPath.Length == 0) continue;
                if (candidatePath.Equals(queryPath, StringComparison.OrdinalIgnoreCase)
                    || candidatePath.StartsWith(queryPath.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)
                    || queryPath.StartsWith(candidatePath.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                {
                    score += 35;
                    reasons.Add("path");
                    break;
                }
            }
        }

        var keywords = plan.Keywords.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList();
        if (keywords.Count > 0)
        {
            var haystack = ((candidate.Summary ?? string.Empty) + "\n" + (candidate.Path ?? string.Empty) + "\n"
                + string.Join(" ", candidate.Tags)).ToLowerInvariant();
            var hits = keywords.Count(k => haystack.Contains(k.ToLowerInvariant(), StringComparison.Ordinal));
            if (hits > 0)
            {
                score += Math.Min(24, hits * 8);
                reasons.Add("keywords=" + hits);
            }
        }

        if (visibilityName is "project" or "global") score += 6;
        else if (visibilityName == "module") score += 4;

        var verification = (candidate.Verification ?? string.Empty).Trim().ToLowerInvariant();
        if (verification is "verified" or "curated")
        {
            score += 6;
            reasons.Add("verification=" + verification);
        }
        if (isCandidate)
        {
            score *= Math.Clamp(plan.CandidateScoreFactor, 0.05d, 1d);
            reasons.Add("status=candidate");
        }
        else
        {
            reasons.Add("status=" + status);
        }

        if (score < -15) return new AssetScoreDecision(false, score, string.Join(",", reasons), "low-score");
        return new AssetScoreDecision(true, score, string.Join(",", reasons));
    }
}
