#nullable enable

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Gather;

/// <summary>跨会话复用键（revision 缺失/unknown 时调用方不得命中 ⇒ fail-closed）。</summary>
/// <param name="View">视图键（防跨视图串源）。</param>
/// <param name="Domain">取数域。</param>
/// <param name="Scope">变更作用域（task/history/view）。</param>
/// <param name="Session">会话实体锚（任务键/历史键/视图键；旧名 Partition）。</param>
/// <param name="Revision">数据真源版本（缺失/unknown 不命中）。</param>
public readonly record struct GatherCacheKey(
    string View,
    string Domain,
    string Scope,
    string Session,
    string Revision);

/// <summary>聚拢快照共享缓存（跨刷新拍的唯一复用载体；键含 session/revision，防跨实体串源）。</summary>
public sealed class GatherReuseCache
{
    private readonly ConcurrentDictionary<GatherCacheKey, object?> _items = new();

    public int Count => _items.Count;

    public bool TryGet(GatherCacheKey key, out object? value) => _items.TryGetValue(key, out value);

    public void Set(GatherCacheKey key, object? value) => _items[key] = value;

    public void Remove(GatherCacheKey key) => _items.TryRemove(key, out _);

    /// <summary>按条件失效（能力/装配跃迁后可定向清理旧快照）。返回移除条数。</summary>
    public int RemoveWhere(Func<GatherCacheKey, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var removed = 0;
        foreach (var pair in _items.Keys)
        {
            if (!predicate(pair)) continue;
            if (_items.TryRemove(pair, out _)) removed++;
        }
        return removed;
    }

    public void Clear() => _items.Clear();
}

/// <summary>
/// 跨会话复用策略：会话锚与版本（数据真源版本）均由宿主提供；任一为空/unknown ⇒ 不命中。
/// <para>框架只认键与版本，不感知领域语义。</para>
/// </summary>
public sealed record GatherReusePolicy(
    string View,
    GatherReuseCache Cache,
    Func<GatherNeedSpec, string?> SessionOf,
    Func<GatherNeedSpec, string?> RevisionOf)
{

    /// <summary>异步版本读取（需触存储/变更流时使用；结果 null/unknown ⇒ 不命中）。</summary>
    public Func<GatherNeedSpec, CancellationToken, Task<string?>>? RevisionAsyncOf { get; init; }

    /// <summary>异步会话锚读取（通常无需；保留与异步版本同口径）。</summary>
    public Func<GatherNeedSpec, CancellationToken, Task<string?>>? SessionAsyncOf { get; init; }

    /// <summary>源就绪门：返回 false 时不命中缓存、不调用生产者、不发布共享缓存（缺省视为就绪）。</summary>
    public Func<GatherNeedSpec, bool>? ReadyOf { get; init; }
}
