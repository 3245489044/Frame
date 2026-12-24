namespace Modules.Frameworks.BaseContextKernel;

/// <summary>复用统计输入行：宿主从资产表读出后投影为该纯值模型。</summary>
public sealed record ReuseAssetRow(
    string AssetId,
    string Kind,
    string? Path,
    string? Summary,
    int ReuseCount,
    string? LastReusedAtUtc,
    string? CreatedByTaskKey);

public sealed record ReuseStatsSummary(
    int TotalAssets,
    int ReusedAssets,
    int TotalReuses,
    double ReuseRate,
    double ExcludingKindReuseRate,
    double RealTasksReuseRate,
    double SelfTestShare,
    IReadOnlyDictionary<string, int> AssetsBySource,
    IReadOnlyDictionary<string, IReadOnlyList<ReuseAssetRow>> ReusedAssetsBySource);

/// <summary>
/// 资产复用统计纯计算：按来源分类聚合复用率/占比与分来源复用明细；分类规则由宿主以委托注入，
/// 内核不内置任何任务来源或业务类型词表。
/// </summary>
public static class ReuseStatsCalculator
{
    public static ReuseStatsSummary Compute(
        int totalAssets,
        int reusedAssets,
        long totalReuses,
        IReadOnlyList<ReuseAssetRow> rows,
        Func<string?, string, string> sourceClassifier,
        IReadOnlyList<string> sourceKeys,
        string realSourceKey,
        string selfTestSourceKey,
        IReadOnlySet<string>? excludedKinds = null,
        int topLimit = 20)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(sourceClassifier);
        ArgumentNullException.ThrowIfNull(sourceKeys);
        excludedKinds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tool_result" };

        var countsBySource = new Dictionary<string, int>(StringComparer.Ordinal);
        var bySource = new Dictionary<string, List<ReuseAssetRow>>(StringComparer.Ordinal);
        foreach (var key in sourceKeys)
        {
            countsBySource[key] = 0;
            bySource[key] = new List<ReuseAssetRow>();
        }

        var allCount = 0;
        var excludingKindTotal = 0;
        var excludingKindReused = 0;
        var realTotal = 0;
        var realReused = 0;
        var selfTestTotal = 0;
        foreach (var row in rows)
        {
            if (row is null) continue;
            var source = sourceClassifier(row.CreatedByTaskKey, row.Kind);
            allCount++;
            countsBySource[source] = (countsBySource.TryGetValue(source, out var count) ? count : 0) + 1;
            if (!excludedKinds.Contains(row.Kind))
            {
                excludingKindTotal++;
                if (row.ReuseCount > 0) excludingKindReused++;
            }
            if (string.Equals(source, realSourceKey, StringComparison.Ordinal))
            {
                realTotal++;
                if (row.ReuseCount > 0) realReused++;
            }
            else if (string.Equals(source, selfTestSourceKey, StringComparison.Ordinal))
            {
                selfTestTotal++;
            }
            if (row.ReuseCount > 0 && bySource.TryGetValue(source, out var bucket) && bucket.Count < topLimit)
                bucket.Add(row);
        }

        var reuseRate = totalAssets > 0 ? Math.Round((double)reusedAssets / totalAssets, 4, MidpointRounding.AwayFromZero) : 0d;
        var excludingRate = excludingKindTotal > 0
            ? Math.Round((double)excludingKindReused / excludingKindTotal, 4, MidpointRounding.AwayFromZero)
            : 0d;
        var realRate = realTotal > 0
            ? Math.Round((double)realReused / realTotal, 4, MidpointRounding.AwayFromZero)
            : 0d;
        var selfShare = allCount > 0
            ? Math.Round((double)selfTestTotal / allCount, 4, MidpointRounding.AwayFromZero)
            : 0d;
        return new ReuseStatsSummary(
            totalAssets,
            reusedAssets,
            (int)Math.Min(int.MaxValue, totalReuses),
            reuseRate,
            excludingRate,
            realRate,
            selfShare,
            countsBySource,
            bySource.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<ReuseAssetRow>)pair.Value, StringComparer.Ordinal));
    }
}
