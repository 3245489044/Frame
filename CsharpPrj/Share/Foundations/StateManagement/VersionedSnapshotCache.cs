#nullable enable

using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Share.StateManagement;

/// <summary>
/// 版本化快照缓存（唯一实现）：键 = (owner, 调用方稳定值键, 版本)，TTL 仅兜底漏事件。
/// <para>
/// string owner 按 ordinal 值相等共享，值类型 owner 按 Equals/GetHashCode 共享；
/// 其他引用 owner 仍由 <see cref="ConditionalWeakTable{TKey,TValue}"/> 弱持有。同一 owner 下的参数条目以值相等的
/// <paramref name="cacheKey"/> 区分，不能把每次新建的 record struct 直接作为弱表 key（装箱后按引用标识）。
/// </para>
/// <para>
/// 不变量：版本不一致 ⇒ 本拍不写/不命中（禁混合快照）；命中标记按 (owner, 值键) 记录。
/// null TTL = 不按时间过期（仅由版本失效）；None + null 是否启用缓存由调用方决定。
/// </para>
/// </summary>
public sealed class VersionedSnapshotCache<TValue> where TValue : class
{
    private sealed class Entry
    {
        public long Version;
        public long StoredAt;
        public bool Hit;
        public TValue? Value;
    }

    private static readonly object DefaultKey = new();

    private readonly ConditionalWeakTable<object, ConcurrentDictionary<object, Entry>> _entries = new();
    private readonly ConcurrentDictionary<object, ConcurrentDictionary<object, Entry>> _valueEntries = new();
    private readonly long? _ttlMs;

    public VersionedSnapshotCache(long ttlMs)
        : this((long?)ttlMs)
    {
    }

    public VersionedSnapshotCache(long? ttlMs)
        => _ttlMs = ttlMs is { } ms && ms < 0 ? 0 : ttlMs;

    /// <summary>指定 owner 在默认值键上的最近一次读取是否命中（兼容旧调用面）。</summary>
    public bool LastHit(object owner) => LastHit(owner, DefaultKey);

    /// <summary>指定 owner + 值键最近一次读取是否命中。</summary>
    public bool LastHit(object owner, object cacheKey)
    {
        if (owner is null || cacheKey is null ||
            !TryGetOwnerEntries(owner, out var entries) ||
            !entries.TryGetValue(cacheKey, out var entry))
        {
            return false;
        }

        lock (entry)
            return entry.Hit;
    }

    /// <summary>按 (owner, 版本) 取默认值键快照；版本不符或超过 TTL ⇒ 未命中。</summary>
    public bool TryGet(object owner, long version, out TValue? value)
        => TryGet(owner, DefaultKey, version, out value);

    /// <summary>
    /// 按 (owner, 值键, 版本) 取快照；版本不符或超过 TTL ⇒ 未命中。
    /// <paramref name="cacheKey"/> 必须是跨调用保持值相等的不可变对象（如 string / 正确实现值相等的 record），
    /// 不得每次传入新装箱的 record struct。
    /// </summary>
    public bool TryGet(object owner, object cacheKey, long version, out TValue? value)
    {
        if (owner is not null && cacheKey is not null &&
            TryGetOwnerEntries(owner, out var entries) &&
            entries.TryGetValue(cacheKey, out var entry))
        {
            lock (entry)
            {
                var ttlExpired = _ttlMs is { } ttl && Environment.TickCount64 - entry.StoredAt > ttl;
                var hit = entry.Version == version && !ttlExpired;
                entry.Hit = hit;
                if (hit)
                {
                    value = entry.Value;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    /// <summary>写入默认值键快照（版本 + 落盘时刻）；刚重建的条目命中标记 = false。</summary>
    public void Put(object owner, long version, TValue value)
        => Put(owner, DefaultKey, version, value);

    /// <summary>写入 (owner, 值键) 快照；刚重建的条目命中标记 = false（本拍归因“已重建”）。</summary>
    public void Put(object owner, object cacheKey, long version, TValue value)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(cacheKey);
        ArgumentNullException.ThrowIfNull(value);

        var entries = GetOrCreateOwnerEntries(owner);
        var entry = entries.GetOrAdd(cacheKey, static _ => new Entry());
        lock (entry)
        {
            entry.Version = version;
            entry.StoredAt = Environment.TickCount64;
            entry.Hit = false;
            entry.Value = value;
        }
    }

    private bool TryGetOwnerEntries(object owner, out ConcurrentDictionary<object, Entry> entries)
    {
        if (IsStableValueOwner(owner))
            return _valueEntries.TryGetValue(owner, out entries!);
        return _entries.TryGetValue(owner, out entries!);
    }

    private ConcurrentDictionary<object, Entry> GetOrCreateOwnerEntries(object owner)
        => IsStableValueOwner(owner)
            ? _valueEntries.GetOrAdd(owner, static _ => new ConcurrentDictionary<object, Entry>())
            : _entries.GetValue(owner, static _ => new ConcurrentDictionary<object, Entry>());

    // string 与值类型按 Equals/GetHashCode 稳定值相等；其他引用 owner 仍由弱表持有，避免全局强引用泄漏。
    private static bool IsStableValueOwner(object owner) => owner is string || owner.GetType().IsValueType;
}
