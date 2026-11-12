#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.LayoutKernel.Scheduling;

/// <summary>
/// 版本化键去重队列：以键为单位的 latest-wins 队列。
/// <para>同键重复注册只保留最新版本；旧版本在消费时经 <see cref="TryConsumeIfLatest"/> 判定过期而丢弃。</para>
/// <para>本类在模块内自持（不引用 Share 的通用实现）：模块禁止依赖 Share，且此处语义需与调度器同版本演进。</para>
/// </summary>
public sealed class LayoutWorkQueue<TKey, TEntry>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Item> _latest;
    private readonly IEqualityComparer<TKey> _keyComparer;
    private long _nextVersion;
    private int _draining;

    private sealed record Item(long Version, TEntry Entry);

    public LayoutWorkQueue(IEqualityComparer<TKey>? keyComparer = null)
    {
        _keyComparer = keyComparer ?? (IEqualityComparer<TKey>)EqualityComparer<TKey>.Default;
        _latest = new ConcurrentDictionary<TKey, Item>(_keyComparer);
    }

    public int Count => _latest.Count;

    /// <summary>注册新版本（latest-wins），返回分配的单调版本号。</summary>
    public long Register(TKey key, TEntry entry)
    {
        var version = Interlocked.Increment(ref _nextVersion);
        _latest[key] = new Item(version, entry);
        return version;
    }

    /// <summary>当前全部条目快照（含各自版本号），供单消费者遍历。</summary>
    public IReadOnlyList<(TKey Key, TEntry Entry, long Version)> Snapshot()
    {
        var items = new List<(TKey, TEntry, long)>(_latest.Count);
        foreach (var kvp in _latest)
            items.Add((kvp.Key, kvp.Value.Entry, kvp.Value.Version));
        return items;
    }

    public bool TryGet(TKey key, out TEntry entry, out long version)
    {
        if (_latest.TryGetValue(key, out var item))
        {
            entry = item.Entry;
            version = item.Version;
            return true;
        }

        entry = default!;
        version = 0;
        return false;
    }

    public bool TryRemove(TKey key) => _latest.TryRemove(key, out _);

    /// <summary>
    /// 仅当 key 仍持有 <paramref name="snapshotVersion"/> 时才移除并返回条目（true）；
    /// 否则（期间被更新为更新版本或已被移除）返回 false——调用方据此丢弃过期条目。
    /// </summary>
    public bool TryConsumeIfLatest(TKey key, long snapshotVersion, out TEntry entry)
    {
        if (_latest.TryGetValue(key, out var item) && item.Version == snapshotVersion)
        {
            _latest.TryRemove(key, out _);
            entry = item.Entry;
            return true;
        }

        entry = default!;
        return false;
    }

    /// <summary>
    /// 单消费者排空：每键只执行最新版本（过期丢弃），执行后出队。
    /// <paramref name="execute"/> 返回 false 表示终止本 pass 的剩余遍历（调用方 break 语义）。
    /// </summary>
    public async Task DrainAllAsync(
        Func<TKey, TEntry, long, Task<bool>> execute,
        Action<TKey, TEntry>? onStale = null,
        int maxPasses = int.MaxValue)
    {
        if (execute == null) throw new ArgumentNullException(nameof(execute));
        if (maxPasses <= 0) maxPasses = 1;

        if (Interlocked.Exchange(ref _draining, 1) == 1)
            return;

        try
        {
            int pass = 0;
            while (_latest.Count > 0 && pass++ < maxPasses)
            {
                foreach (var (key, entry, version) in Snapshot())
                {
                    if (!TryConsumeIfLatest(key, version, out var current))
                    {
                        onStale?.Invoke(key, entry);
                        continue;
                    }

                    if (!await execute(key, current, version).ConfigureAwait(true))
                        break;
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _draining, 0);
        }
    }
}
