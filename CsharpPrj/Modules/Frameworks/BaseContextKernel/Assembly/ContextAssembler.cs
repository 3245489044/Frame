using System.Globalization;
using System.Text;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>统一上下文装配中的资产条目（由宿主检索/打分后传入，Frame 负责预算与渲染）。</summary>
public sealed record ContextAssemblyAsset(
    string AssetId,
    string Kind,
    string? Path,
    string? Summary,
    string? ContentDigest,
    string? SourceDigest,
    string Verification,
    string Visibility,
    double Score,
    int ReuseCount,
    string? CreatedByTaskKey = null,
    string? UpdatedAtUtc = null,
    string? Reason = null,
    int TokenEstimate = 0)
{
    public string? SourceKind { get; init; }
    public string? Status { get; init; }
    public string? Origin { get; init; }
    public bool ConflictFlag { get; init; }
}

public sealed record ContextAssemblyDrop(string ItemId, string Reason);

public sealed record ContextAssemblyBudgetBreakdown(
    int MaxChars,
    int BaseChars,
    int AssetChars,
    int BaseEntries,
    int BaseEntriesDropped,
    int AssetReserveChars,
    IReadOnlyDictionary<string, int> AssetDropsByReason);

public sealed record ContextAssemblyRequest
{
    public required BaseContextPack BasePack { get; init; }
    public int MaxChars { get; init; } = 12000;
    public string? TaskKey { get; init; }
    public IReadOnlyList<ContextAssemblyAsset> Assets { get; init; } = Array.Empty<ContextAssemblyAsset>();
    public int MaxAssets { get; init; } = 12;
    public bool RenderBaseDrops { get; init; } = true;
    /// <summary>资产预留预算比例（默认 30%：base ≤70%、assets ≥30%）；0 关闭预留。</summary>
    public double AssetReserveRatio { get; init; } = 0.30;
}

public sealed record ContextAssemblyResult(
    string Text,
    IReadOnlyList<string> SelectedAssetIds,
    IReadOnlyList<ContextAssemblyDrop> Drops,
    int Chars,
    int SelectedEntries,
    ContextAssemblyBudgetBreakdown? BudgetBreakdown = null);

/// <summary>
/// 统一上下文装配器：合并 BaseHistory/BaseTask 包与跨任务资产，按字符预算渲染确定性文本；
/// 默认先按优先级为资产预留预算再渲染 base，所有丢弃项均给出原因，不做切掉资产段的末尾硬截断。
/// </summary>
public static class ContextAssembler
{
    public const string AssetSectionHeader = "跨任务可复用资产（按模块/标签/路径检索，digest 去重，仅作参考）：";

    public static ContextAssemblyResult Assemble(ContextAssemblyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.BasePack is null) throw new ArgumentNullException(nameof(request.BasePack));
        var maxChars = Math.Max(256, request.MaxChars);
        var drops = new List<ContextAssemblyDrop>();
        var basePackDrops = new List<ContextAssemblyDrop>();
        var assetDrops = new List<ContextAssemblyDrop>();
        var assetDropReasons = new Dictionary<string, int>(StringComparer.Ordinal);

        if (request.RenderBaseDrops && request.BasePack.Drops.Count > 0)
        {
            foreach (var drop in request.BasePack.Drops)
                drops.Add(new ContextAssemblyDrop(drop.EntryId, "base:" + drop.Reason));
        }

        var ratio = double.IsFinite(request.AssetReserveRatio)
            ? Math.Clamp(request.AssetReserveRatio, 0d, 0.8d)
            : 0.30d;
        var orderedAssets = request.Assets
            .Where(a => a is not null)
            .OrderByDescending(AssetPriorityRank)
            .ThenByDescending(a => a.Score)
            .ThenByDescending(a => a.ReuseCount)
            .ThenBy(a => a.AssetId, StringComparer.Ordinal)
            .ToList();
        var hasAssets = orderedAssets.Count > 0;
        var reserve = hasAssets && ratio > 0d ? (int)Math.Floor(maxChars * ratio) : 0;

        var selectedIds = new List<string>();
        var assetLines = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenDigests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddAssetDrop(string id, string reason)
        {
            assetDrops.Add(new ContextAssemblyDrop(id, reason));
            assetDropReasons[reason] = assetDropReasons.TryGetValue(reason, out var count) ? count + 1 : 1;
        }

        int SelectAssets(int assetBudget)
        {
            var usedAsset = 0;
            var maxAssets = Math.Max(0, request.MaxAssets);
            foreach (var asset in orderedAssets)
            {
                if (selectedIds.Count >= maxAssets)
                {
                    AddAssetDrop(asset.AssetId, "max-assets");
                    continue;
                }
                if (!seenIds.Add(asset.AssetId)) continue;
                if (!string.IsNullOrWhiteSpace(asset.ContentDigest) && !seenDigests.Add(asset.ContentDigest!))
                {
                    AddAssetDrop(asset.AssetId, "duplicate-digest");
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(asset.Path) && !seenPaths.Add(asset.Path!))
                {
                    AddAssetDrop(asset.AssetId, "duplicate-path");
                    continue;
                }

                var line = RenderAssetLine(asset);
                var cost = line.Length + (assetLines.Count > 0 ? 1 : AssetSectionHeader.Length + 1);
                if (usedAsset + cost > assetBudget)
                {
                    AddAssetDrop(asset.AssetId, "budget");
                    continue;
                }
                assetLines.Add(line);
                selectedIds.Add(asset.AssetId);
                usedAsset += cost;
            }
            return usedAsset;
        }

        (string Text, int Chars, int SelectedCount, int DroppedCount) BuildBase(int baseBudget)
        {
            var entries = request.BasePack.Entries;
            if (entries.Count == 0) return ("", 0, 0, 0);
            var headerCost = BaseContextPlanner.RenderHeader(request.BasePack).Length + 1;
            var used = headerCost;
            var body = new StringBuilder();
            var selectedEntries = new List<BaseContextPackEntry>();
            var dropped = 0;
            foreach (var entry in entries)
            {
                var line = BaseContextPlanner.RenderEntry(entry);
                var cost = line.Length + 1;
                if (used + cost > baseBudget)
                {
                    basePackDrops.Add(new ContextAssemblyDrop(entry.EntryId, "base:budget"));
                    dropped++;
                    continue;
                }
                selectedEntries.Add(entry);
                body.Append(line).Append('\n');
                used += cost;
            }
            if (selectedEntries.Count == 0) return ("", 0, 0, dropped);
            var header = BaseContextPlanner.RenderHeader(
                request.BasePack.ScopeKey,
                selectedEntries.Count,
                selectedEntries.Sum(e => e.Chars),
                request.BasePack.Digest);
            var text = (header + "\n" + body.ToString()).TrimEnd();
            return (text, text.Length, selectedEntries.Count, dropped);
        }

        string baseText;
        int baseChars;
        int baseSelected;
        int baseDropped;
        int assetChars;
        if (reserve > 0)
        {
            assetChars = SelectAssets(reserve);
            var baseBudget = Math.Max(0, maxChars - reserve - 1);
            (baseText, baseChars, baseSelected, baseDropped) = BuildBase(baseBudget);
        }
        else
        {
            (baseText, baseChars, baseSelected, baseDropped) = BuildBase(maxChars);
            var assetBudget = Math.Max(0, maxChars - baseChars - (baseChars > 0 ? 1 : 0));
            assetChars = SelectAssets(assetBudget);
        }

        drops.AddRange(basePackDrops);
        drops.AddRange(assetDrops);

        var text = baseText;
        if (assetLines.Count > 0)
        {
            var assetText = string.Join("\n", assetLines.Prepend(AssetSectionHeader));
            text = string.IsNullOrWhiteSpace(text) ? assetText : text + "\n" + assetText;
        }

        var breakdown = new ContextAssemblyBudgetBreakdown(
            maxChars,
            baseChars,
            assetChars,
            baseSelected,
            baseDropped,
            reserve,
            assetDropReasons);
        return new ContextAssemblyResult(text, selectedIds, drops, text.Length, baseSelected, breakdown);
    }

    private static int AssetPriorityRank(ContextAssemblyAsset asset)
    {
        var kind = (asset.Kind ?? string.Empty).Trim().ToLowerInvariant();
        var rank = kind switch
        {
            "distilled_data" => 100,
            "output_asset" => 80,
            "finding" => 70,
            "verification" => 60,
            "artifact" => 50,
            "file_snapshot" => 40,
            "context_pattern" => 30,
            "context_graph" => 25,
            "context_sample" => 20,
            "tool_result" => 10,
            _ => 15,
        };
        var verification = (asset.Verification ?? string.Empty).Trim().ToLowerInvariant();
        if (verification == "curated") rank += 25;
        else if (verification == "verified") rank += 20;
        else if (verification == "observed") rank += 5;
        var status = (asset.Status ?? string.Empty).Trim().ToLowerInvariant();
        if (status == "verified") rank += 15;
        if (string.Equals(asset.SourceKind, "distill", StringComparison.OrdinalIgnoreCase)) rank += 20;
        if (asset.ConflictFlag) rank -= 50;
        return rank;
    }

    public static string RenderAssetSection(IEnumerable<ContextAssemblyAsset> assets, int maxAssets = 10)
    {
        var lines = new List<string> { AssetSectionHeader };
        var count = 0;
        foreach (var asset in assets)
        {
            if (asset is null) continue;
            if (count++ >= maxAssets) break;
            lines.Add(RenderAssetLine(asset));
        }

        return string.Join("\n", lines);
    }

    public static string RenderAssetLine(ContextAssemblyAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var target = asset.Path ?? asset.Summary ?? asset.AssetId;
        if (target.Length > 160) target = target[..160];
        var sourceSuffix = string.Equals(asset.SourceKind, "distill", StringComparison.OrdinalIgnoreCase)
            || string.Equals(asset.Kind, "distilled_data", StringComparison.OrdinalIgnoreCase)
            ? " source=distilled"
            : string.Empty;
        var statusSuffix = string.IsNullOrWhiteSpace(asset.Status)
            ? string.Empty
            : " status=" + asset.Status.Trim().ToLowerInvariant();
        return "- " + asset.Kind
            + sourceSuffix
            + statusSuffix
            + " score=" + asset.Score.ToString("0.0", CultureInfo.InvariantCulture)
            + " verification=" + asset.Verification
            + " reuse=" + asset.ReuseCount.ToString(CultureInfo.InvariantCulture)
            + " path/summary=" + target;
    }
}
