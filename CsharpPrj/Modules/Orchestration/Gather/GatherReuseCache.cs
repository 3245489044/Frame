#nullable enable

using System;
using System.Collections.Concurrent;

namespace Modules.Gather;

/// <summary>跨会话复用键（revision 缺失/unknown 时调用方不得命中 ⇒ fail-closed）。</summary>
public readonly record struct GatherCacheKey(
    string View,
    string Domain,
    string Scope,
    string Partition,
    string Revision);

/// <summary>聚拢快照共享缓存（跨刷新拍的唯一复用载体；键含 revision/partition，防跨实体串源）。</summary>
public sealed class GatherReuseCache
{
    private readonly ConcurrentDictionary<GatherCacheKey, object?> _items = new();

    public int Count => _items.Count;

    public bool TryGet(GatherCacheKey key, out object? value) => _items.TryGetValue(key, out value);

    public void Set(GatherCacheKey key, object? value) => _items[key] = value;

    public void Remove(GatherCacheKey key) => _items.TryRemove(key, out _);

    public void Clear() => _items.Clear();
}

/// <summary>
/// 跨会话复用策略：分区（实体锚）与版本（数据真源版本）均由宿主提供；任一为空/unknown ⇒ 不命中。
/// <para>框架只认键与版本，不感知领域语义。</para>
/// </summary>
public sealed record GatherReusePolicy(
    string View,
    GatherReuseCache Cache,
    Func<GatherNeedSpec, string?> PartitionOf,
    Func<GatherNeedSpec, string?> RevisionOf);
