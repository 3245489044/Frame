namespace Modules.Frameworks.BaseContextKernel;

/// <summary>资产选取评分投影：宿主把候选统一投影为该纯值模型后交给内核排序/裁剪。</summary>
public sealed record AssetSelectionItem(
    string AssetId,
    string Kind,
    string Status,
    string? Path,
    string? ContentDigest,
    string? Summary,
    int TokenEstimate,
    double Score,
    string Verification,
    double Confidence,
    string? UpdatedAtUtc);

/// <summary>资产选取策略：数量/字符预算、candidate 配额与可选优先级函数；缺省函数按 0 处理。</summary>
public sealed record AssetSelectionOptions(
    int MaxAssets,
    int MaxChars,
    int MaxCandidateAssets = 2,
    double MaxCandidateRatio = 0.2d,
    Func<string, int>? KindPriority = null,
    Func<string, int>? StatusRank = null,
    Func<string, int>? VerificationRank = null);

public sealed record AssetSelectionDrop(string AssetId, string Reason);

public sealed record AssetSelectionPlan<TCandidate>(
    IReadOnlyList<TCandidate> Selected,
    IReadOnlyList<AssetSelectionDrop> Drops,
    int UsedChars,
    bool Truncated,
    int SelectedCandidateCount);

/// <summary>
/// 通用资产选取计划：按分数与宿主优先级排序 → digest/path 去重 → candidate 配额 → 字符预算裁剪；
/// 预算不足/配额/截断原因显式输出，不依赖具体存储或领域词表。
/// </summary>
public static class AssetSelectionPlanner
{
    public static AssetSelectionPlan<TCandidate> Plan<TCandidate>(
        IReadOnlyList<TCandidate> candidates,
        Func<TCandidate, AssetSelectionItem> project,
        AssetSelectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(options);

        var maxAssets = Math.Max(1, options.MaxAssets);
        var maxChars = Math.Max(0, options.MaxChars);
        var ordered = candidates
            .Select(candidate => (Candidate: candidate, Item: project(candidate)))
            .OrderByDescending(pair => pair.Item.Score)
            .ThenByDescending(pair => options.KindPriority?.Invoke(pair.Item.Kind) ?? 0)
            .ThenByDescending(pair => options.StatusRank?.Invoke(pair.Item.Status) ?? 0)
            .ThenByDescending(pair => options.VerificationRank?.Invoke(pair.Item.Verification) ?? 0)
            .ThenByDescending(pair => pair.Item.Confidence)
            .ThenByDescending(pair => pair.Item.UpdatedAtUtc, StringComparer.Ordinal)
            .ToList();

        var candidateQuota = options.MaxCandidateAssets <= 0
            ? 0
            : Math.Max(1, Math.Min(options.MaxCandidateAssets,
                (int)Math.Floor(maxAssets * Math.Clamp(options.MaxCandidateRatio, 0d, 1d))));
        var selected = new List<TCandidate>();
        var drops = new List<AssetSelectionDrop>();
        var seenDigests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selectedCandidates = 0;
        var usedChars = 0;
        var truncated = false;

        foreach (var pair in ordered)
        {
            var item = pair.Item;
            if (selected.Count >= maxAssets)
            {
                truncated = true;
                break;
            }
            var dedupeKey = !string.IsNullOrWhiteSpace(item.ContentDigest)
                ? "d:" + item.ContentDigest
                : item.Kind + "|" + item.Path + "|" + item.Summary;
            if (!seenDigests.Add(dedupeKey)) continue;
            if (!string.IsNullOrWhiteSpace(item.Path) && !seenPaths.Add(item.Path!)) continue;
            var isCandidate = string.Equals(item.Status, "candidate", StringComparison.OrdinalIgnoreCase);
            if (isCandidate && selectedCandidates >= candidateQuota)
            {
                drops.Add(new AssetSelectionDrop(item.AssetId, "candidate-quota"));
                continue;
            }
            var cost = Math.Max(80, Math.Max(item.TokenEstimate * 4,
                (item.Summary?.Length ?? 0) + (item.Path?.Length ?? 0)));
            if (selected.Count > 0 && usedChars + cost > maxChars)
            {
                truncated = true;
                continue;
            }
            usedChars += cost;
            if (isCandidate) selectedCandidates++;
            selected.Add(pair.Candidate);
        }

        return new AssetSelectionPlan<TCandidate>(selected, drops, usedChars, truncated, selectedCandidates);
    }
}
