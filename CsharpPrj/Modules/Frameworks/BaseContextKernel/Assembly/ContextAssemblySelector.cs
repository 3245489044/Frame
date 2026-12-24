namespace Modules.Frameworks.BaseContextKernel;

public sealed record ContextAssemblySelection<TAsset>(
    IReadOnlyList<TAsset> Assembled,
    IReadOnlyList<TAsset> Injected,
    ContextAssemblyResult Assembly,
    int Overlapped);

/// <summary>
/// 统一装配选择流程：候选资产按排除路径过滤 → 统一装配预算 → 按选中 ID 顺序还原实际注入项。
/// 资产身份、路径与装配视图由委托提供；预算与丢弃/截断规则全部来自 ContextAssembler。
/// </summary>
public static class ContextAssemblySelector
{
    public static ContextAssemblySelection<TAsset> Select<TAsset>(
        IEnumerable<TAsset> candidates,
        IReadOnlySet<string>? excludedPaths,
        Func<TAsset, string?> pathOf,
        Func<string, string> normalizePath,
        Func<TAsset, string> idOf,
        Func<TAsset, ContextAssemblyAsset> toAssemblyAsset,
        BaseContextPack pack,
        int maxChars,
        int maxAssets,
        string? taskKey = null,
        double assetReserveRatio = 0.30)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(pathOf);
        ArgumentNullException.ThrowIfNull(normalizePath);
        ArgumentNullException.ThrowIfNull(idOf);
        ArgumentNullException.ThrowIfNull(toAssemblyAsset);
        ArgumentNullException.ThrowIfNull(pack);

        var assembled = new List<TAsset>();
        var overlapped = 0;
        foreach (var asset in candidates)
        {
            var path = pathOf(asset);
            if (excludedPaths is not null && excludedPaths.Count > 0
                && !string.IsNullOrWhiteSpace(path)
                && excludedPaths.Contains(normalizePath(path!)))
            {
                overlapped++;
                continue;
            }
            assembled.Add(asset);
        }

        var assembly = ContextAssembler.Assemble(new ContextAssemblyRequest
        {
            BasePack = pack,
            Assets = assembled.Select(toAssemblyAsset).ToArray(),
            MaxChars = maxChars,
            MaxAssets = maxAssets,
            TaskKey = taskKey,
            AssetReserveRatio = assetReserveRatio,
        });

        var byId = new Dictionary<string, TAsset>(StringComparer.Ordinal);
        foreach (var asset in assembled) byId.TryAdd(idOf(asset), asset);
        var injected = new List<TAsset>();
        foreach (var id in assembly.SelectedAssetIds)
        {
            if (byId.TryGetValue(id, out var asset)) injected.Add(asset);
        }

        return new ContextAssemblySelection<TAsset>(assembled, injected, assembly, overlapped);
    }
}
