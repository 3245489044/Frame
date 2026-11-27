namespace Modules.Foundations.Collections.Keyed;

/// <summary>
/// 层级展平（通用；纯函数）—— 按 <c>parent</c> 关系把轴项集合展成 <c>(项, 深度)</c> 序列。
/// <para>
/// 判据：根项必须存在且无父；除根外的每个轴项都必须可达；环 / 孤儿（父未声明）/ 多根 / 重复 id ⇒ 抛（文案带 id 清单）。
/// 子序 = 输入声明序（禁排序重写：声明序即呈现序）。
/// </para>
/// </summary>
public static class KeyedHierarchy
{
    /// <summary>展平为 (项, 深度) 序列（根深度 = 0；先序 = 声明序）。</summary>
    /// <param name="items">全部轴项（声明序）。</param>
    /// <param name="idOf">项 → id。</param>
    /// <param name="parentOf">项 → 父 id（null/空白 = 顶层；根之外出现顶层 ⇒ 多根）。</param>
    /// <param name="rootId">唯一根项 id（必须存在）。</param>
    /// <typeparam name="T">项类型（引用类型）。</typeparam>
    public static IReadOnlyList<(T Item, int Depth)> Flatten<T>(
        IReadOnlyList<T> items, Func<T, string> idOf, Func<T, string?> parentOf, string rootId)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(idOf);
        ArgumentNullException.ThrowIfNull(parentOf);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootId);

        var byId = new Dictionary<string, T>(items.Count, StringComparer.Ordinal);
        var order = new List<string>(items.Count);
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            var id = idOf(item);
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new InvalidOperationException("层级展平：轴项缺 id。");
            }

            if (!byId.TryAdd(id, item))
            {
                throw new InvalidOperationException($"层级展平：id 重复 '{id}'（每项恰一行）。");
            }

            order.Add(id);
        }

        if (!byId.ContainsKey(rootId))
        {
            throw new InvalidOperationException($"层级展平：根项不存在 '{rootId}'。");
        }

        var roots = new List<string>();
        var children = new Dictionary<string, List<string>>(items.Count, StringComparer.Ordinal);
        var orphans = new List<string>();
        foreach (var id in order)
        {
            var parent = parentOf(byId[id]);
            if (string.IsNullOrWhiteSpace(parent))
            {
                roots.Add(id);
                continue;
            }

            if (!byId.ContainsKey(parent!))
            {
                orphans.Add(id);
                continue;
            }

            if (!children.TryGetValue(parent!, out var bucket))
            {
                bucket = new List<string>();
                children[parent!] = bucket;
            }

            bucket.Add(id);
        }

        if (orphans.Count > 0)
        {
            throw new InvalidOperationException(
                $"层级展平：孤儿项（父未声明）{string.Join(",", orphans)}（根 '{rootId}'）。");
        }

        if (roots.Count != 1 || !string.Equals(roots[0], rootId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"层级展平：多根 {string.Join(",", roots)}（唯一根须为 '{rootId}'）。");
        }

        var result = new List<(T Item, int Depth)>(items.Count);
        var path = new HashSet<string>(StringComparer.Ordinal);
        Visit(rootId, 0, byId, children, path, result);

        if (result.Count != byId.Count)
        {
            var unreachable = order.Where(id => !path.Contains(id)).ToArray();
            // 环：可达集合与全集不等时，未访问的必为环上节点（父链闭合）。
            throw new InvalidOperationException($"层级展平：存在环或不可达项 {string.Join(",", unreachable)}。");
        }

        return result;
    }

    private static void Visit<T>(
        string id,
        int depth,
        IReadOnlyDictionary<string, T> byId,
        IReadOnlyDictionary<string, List<string>> children,
        HashSet<string> path,
        List<(T Item, int Depth)> result)
        where T : class
    {
        if (!path.Add(id))
        {
            throw new InvalidOperationException($"层级展平：检测到环（重复进入 '{id}'）。");
        }

        result.Add((byId[id], depth));
        if (children.TryGetValue(id, out var bucket))
        {
            foreach (var child in bucket)
            {
                Visit(child, depth + 1, byId, children, path, result);
            }
        }
    }
}
