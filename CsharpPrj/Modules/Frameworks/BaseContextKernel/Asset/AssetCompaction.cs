using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

public enum AssetCompactionActionKind
{
    Keep = 0,
    Merge = 1,
    Supersede = 2,
    Archive = 3,
    Drop = 4,
}

public sealed record AssetCompactionAction(
    string ItemId,
    AssetCompactionActionKind Action,
    string? KeepItemId = null,
    string Reason = "");

public sealed record AssetCompactionCandidate(
    string AssetId,
    string CanonicalKey,
    string Kind,
    string? ContentDigest,
    string? ScopeKey,
    string Verification,
    int ReuseCount,
    int SourceCount,
    DateTimeOffset? UpdatedAtUtc,
    bool IsAlive = true,
    bool IsEmpty = false);

/// <summary>资产去重/压缩计划：同 canonical key（或内容+作用域）只保留一个主体，其余合并来源引用。</summary>
public static class AssetCompactionPlanner
{
    public static IReadOnlyList<AssetCompactionAction> PlanAssets(IEnumerable<AssetCompactionCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var actions = new List<AssetCompactionAction>();
        var list = candidates.Where(c => c is not null).ToList();
        foreach (var empty in list.Where(c => c.IsEmpty || !c.IsAlive))
        {
            actions.Add(new AssetCompactionAction(empty.AssetId,
                empty.IsAlive ? AssetCompactionActionKind.Archive : AssetCompactionActionKind.Drop,
                Reason: empty.IsAlive ? "empty-content" : "not-alive"));
        }

        var alive = list.Where(c => c.IsAlive && !c.IsEmpty)
            .OrderByDescending(c => VerificationRank(c.Verification))
            .ThenByDescending(c => c.ReuseCount)
            .ThenByDescending(c => c.SourceCount)
            .ThenByDescending(c => c.UpdatedAtUtc ?? DateTimeOffset.MinValue)
            .ThenBy(c => c.AssetId, StringComparer.Ordinal)
            .ToList();
        var dedupe = DistillDeduplicator.Dedupe(alive.Select(c => new DistillRecord(
            c.AssetId, c.Kind, contentDigest: c.ContentDigest, summary: c.CanonicalKey,
            evidenceRefs: new[] { c.AssetId })).ToList());
        var uniqueIds = new HashSet<string>(dedupe.Unique.Select(r => r.RecordId), StringComparer.Ordinal);
        var byId = alive.ToDictionary(c => c.AssetId, StringComparer.Ordinal);
        foreach (var drop in dedupe.Drops)
        {
            if (!byId.TryGetValue(drop.ItemId, out var dropped)) continue;
            var keeper = string.IsNullOrWhiteSpace(dropped.ContentDigest)
                ? null
                : alive.FirstOrDefault(c => uniqueIds.Contains(c.AssetId)
                    && string.Equals(c.ContentDigest, dropped.ContentDigest, StringComparison.OrdinalIgnoreCase));
            if (keeper is null) continue;
            actions.Add(new AssetCompactionAction(dropped.AssetId, AssetCompactionActionKind.Merge,
                keeper.AssetId, drop.Reason));
        }
        var uniqueAlive = alive.Where(c => uniqueIds.Contains(c.AssetId))
            .GroupBy(c => string.IsNullOrWhiteSpace(c.CanonicalKey)
                ? (c.Kind + "|" + (c.ScopeKey ?? string.Empty) + "|" + (c.ContentDigest ?? string.Empty))
                : c.CanonicalKey, StringComparer.OrdinalIgnoreCase);
        foreach (var group in uniqueAlive)
        {
            var ordered = group.ToList();
            var keeper = ordered[0];
            actions.Add(new AssetCompactionAction(keeper.AssetId, AssetCompactionActionKind.Keep, Reason: "canonical-survivor"));
            foreach (var duplicate in ordered.Skip(1))
                actions.Add(new AssetCompactionAction(duplicate.AssetId, AssetCompactionActionKind.Merge,
                    keeper.AssetId, "duplicate-canonical-key"));
        }
        return actions;
    }

    private static int VerificationRank(string? verification)
    {
        var value = (verification ?? string.Empty).Trim().ToLowerInvariant();
        if (value.StartsWith("verified") || value == "recorded") return 4;
        if (value == "observed") return 3;
        if (value == "candidate") return 2;
        if (value == "failed") return 0;
        return 1;
    }
}

public sealed record BaseHistoryCompactionCandidate(
    string EntryId,
    string ScopeKey,
    string? TaskFamily,
    string Kind,
    string Title,
    string ContentDigest,
    string Status,
    DateTimeOffset? UpdatedAtUtc,
    int UseCount);

/// <summary>基础历史压缩计划：同一作用域/任务族/条目键只保留最新 active，其余 supersede。</summary>
public static class BaseHistoryCompactionPlanner
{
    public static IReadOnlyList<AssetCompactionAction> Plan(IEnumerable<BaseHistoryCompactionCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var actions = new List<AssetCompactionAction>();
        var list = candidates.Where(c => c is not null).ToList();
        foreach (var inactive in list.Where(c => !string.Equals(c.Status, "active", StringComparison.OrdinalIgnoreCase)))
            actions.Add(new AssetCompactionAction(inactive.EntryId, AssetCompactionActionKind.Archive, Reason: "already-inactive"));

        var activeGroups = list.Where(c => string.Equals(c.Status, "active", StringComparison.OrdinalIgnoreCase))
            .GroupBy(c => string.Join("\u001f", c.ScopeKey, c.TaskFamily ?? "*", c.Kind, c.Title, c.ContentDigest),
                StringComparer.OrdinalIgnoreCase);
        foreach (var group in activeGroups)
        {
            var ordered = group
                .OrderByDescending(c => c.UpdatedAtUtc ?? DateTimeOffset.MinValue)
                .ThenByDescending(c => c.UseCount)
                .ThenBy(c => c.EntryId, StringComparer.Ordinal)
                .ToList();
            var keeper = ordered[0];
            actions.Add(new AssetCompactionAction(keeper.EntryId, AssetCompactionActionKind.Keep, Reason: "latest-active"));
            foreach (var old in ordered.Skip(1))
                actions.Add(new AssetCompactionAction(old.EntryId, AssetCompactionActionKind.Supersede,
                    keeper.EntryId, "stale-duplicate-history"));
        }
        return actions;
    }
}

public sealed record DerivedCompactionItem(
    string ItemId,
    string BucketKey,
    string? Signature,
    bool IsEmpty,
    bool IsSuccessful,
    int VariantCount,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>派生资产压缩：空内容归档；同签名仅保留代表项，其余合并；低价值单例按策略降级。</summary>
public static class DerivedAssetCompactionPlanner
{
    public static IReadOnlyList<AssetCompactionAction> Plan(IEnumerable<DerivedCompactionItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var actions = new List<AssetCompactionAction>();
        var list = items.Where(i => i is not null).ToList();
        foreach (var empty in list.Where(i => i.IsEmpty))
            actions.Add(new AssetCompactionAction(empty.ItemId, AssetCompactionActionKind.Archive, Reason: "empty-derived"));

        var nonEmpty = list.Where(i => !i.IsEmpty);
        foreach (var group in nonEmpty.GroupBy(i => string.Join("\u001f", i.BucketKey, i.Signature ?? string.Empty),
                     StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group
                .OrderByDescending(i => i.IsSuccessful)
                .ThenByDescending(i => i.VariantCount)
                .ThenByDescending(i => i.UpdatedAtUtc ?? DateTimeOffset.MinValue)
                .ThenBy(i => i.ItemId, StringComparer.Ordinal)
                .ToList();
            var keeper = ordered[0];
            actions.Add(new AssetCompactionAction(keeper.ItemId, AssetCompactionActionKind.Keep, Reason: "representative"));
            foreach (var duplicate in ordered.Skip(1))
                actions.Add(new AssetCompactionAction(duplicate.ItemId, AssetCompactionActionKind.Merge,
                    keeper.ItemId, "duplicate-signature"));
        }
        return actions;
    }
}
