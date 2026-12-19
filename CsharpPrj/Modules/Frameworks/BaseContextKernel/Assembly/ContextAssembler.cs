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

public sealed record ContextAssemblyRequest
{
    public required BaseContextPack BasePack { get; init; }
    public int MaxChars { get; init; } = 12000;
    public string? TaskKey { get; init; }
    public IReadOnlyList<ContextAssemblyAsset> Assets { get; init; } = Array.Empty<ContextAssemblyAsset>();
    public int MaxAssets { get; init; } = 12;
    public bool RenderBaseDrops { get; init; } = true;
}

public sealed record ContextAssemblyResult(
    string Text,
    IReadOnlyList<string> SelectedAssetIds,
    IReadOnlyList<ContextAssemblyDrop> Drops,
    int Chars,
    int SelectedEntries);

/// <summary>
/// 统一上下文装配器：合并 BaseHistory/BaseTask 包与跨任务资产，按字符预算渲染确定性文本；
/// 所有丢弃项均给出原因，普通新会话与续跑路径共用同一渲染规则。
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
        var baseBuilder = new StringBuilder();
        if (request.BasePack.Entries.Count > 0)
        {
            baseBuilder.Append(BaseContextPlanner.Render(request.BasePack));
        }
        else if (request.RenderBaseDrops && request.BasePack.Drops.Count > 0)
        {
            // 没有入选条目时不单独渲染 drops（避免把纯拒绝列表注入 prompt），但可在结果 drops 中保留。
            foreach (var drop in request.BasePack.Drops)
                drops.Add(new ContextAssemblyDrop(drop.EntryId, "base:" + drop.Reason));
        }

        var baseText = baseBuilder.ToString().TrimEnd();
        var lines = new List<string>();
        var selectedIds = new List<string>();
        var used = baseText.Length;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenDigests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var maxAssets = Math.Max(0, request.MaxAssets);
        var headerAdded = false;

        foreach (var asset in request.Assets)
        {
            if (asset is null) continue;
            if (selectedIds.Count >= maxAssets)
            {
                drops.Add(new ContextAssemblyDrop(asset.AssetId, "max-assets"));
                continue;
            }

            if (!seenIds.Add(asset.AssetId)) continue;
            if (!string.IsNullOrWhiteSpace(asset.ContentDigest) && !seenDigests.Add(asset.ContentDigest!))
            {
                drops.Add(new ContextAssemblyDrop(asset.AssetId, "duplicate-digest"));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(asset.Path) && !seenPaths.Add(asset.Path!))
            {
                drops.Add(new ContextAssemblyDrop(asset.AssetId, "duplicate-path"));
                continue;
            }

            var line = RenderAssetLine(asset);
            var cost = line.Length + (headerAdded ? 1 : AssetSectionHeader.Length + 1);
            if (used + cost > maxChars)
            {
                drops.Add(new ContextAssemblyDrop(asset.AssetId, "budget"));
                continue;
            }

            if (!headerAdded)
            {
                lines.Add(AssetSectionHeader);
                headerAdded = true;
            }

            lines.Add(line);
            selectedIds.Add(asset.AssetId);
            used += cost;
        }

        var text = baseText;
        if (lines.Count > 0)
        {
            var assetText = string.Join("\n", lines);
            text = string.IsNullOrWhiteSpace(text) ? assetText : text + "\n" + assetText;
        }

        if (text.Length > maxChars) text = text[..maxChars];
        return new ContextAssemblyResult(text, selectedIds, drops, text.Length, request.BasePack.Entries.Count);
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
