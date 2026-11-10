#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 容器材质索引（**唯一实现**）：容器声明 → 「容器键 → 槽 → 材质」。
/// <para>装配器的 draw / property 两面、Agent 宿主与测试都只调本类；禁各自再写一遍
/// 「跳过空材质 / <c>Id</c> 主键 / <c>Key</c> 别名 / 比较器」这套规则——
/// 同一份声明被两处各写一遍时，只要有一处走样（例如 TryAdd 条件不同），
/// 进程里就会出现两个语义不同的同名目录，任何读数都无法互证。</para>
/// <para>规则（声明面结构事实）：空材质容器不入表；<c>Id</c> 入表；<c>Key</c> 与 <c>Id</c> 不同时再入一次别名。</para>
/// </summary>
public static class SurfaceMaterialIndex
{
    /// <summary>多视图（声明序）合并构建；同键先到者保留（声明序即优先级）。</summary>
    /// <param name="surfaces">已解析视图（声明序）。</param>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> Build(
        IEnumerable<ResolvedSurface> surfaces)
    {
        ArgumentNullException.ThrowIfNull(surfaces);
        var byKey = new Dictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>(StringComparer.Ordinal);
        foreach (var surface in surfaces)
        {
            foreach (var container in surface.Containers)
            {
                Add(byKey, container);
            }
        }

        return byKey;
    }

    /// <summary>单视图容器集合构建。</summary>
    /// <param name="containers">容器（声明序）。</param>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> Build(
        IEnumerable<ResolvedContainer> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        var byKey = new Dictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            Add(byKey, container);
        }

        return byKey;
    }

    private static void Add(
        Dictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> byKey, ResolvedContainer container)
    {
        if (container.Materials.Count == 0) return;
        byKey.TryAdd(container.Id, container.Materials);
        if (!string.Equals(container.Key, container.Id, StringComparison.Ordinal))
        {
            byKey.TryAdd(container.Key, container.Materials);
        }
    }
}
