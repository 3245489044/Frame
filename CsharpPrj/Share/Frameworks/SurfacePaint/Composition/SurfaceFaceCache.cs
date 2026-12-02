#nullable enable

using System;
using System.Collections.Generic;
using Share.SurfacePaint.Carrier;

namespace Share.SurfacePaint.Composition;

/// <summary>
/// 按「目标 + 修订」索引的实验性 face 缓存（本层未接入生产；生产卡面缓存是
/// <see cref="Share.SurfacePaint.Hosting.SurfaceCardFaceCache"/>，两者不得同时对同一窗口生效）。
/// <para>命中即复用，未命中才调用生产者：稳态拍不应重复产面。
/// 失效按共享 <see cref="SurfaceInvalidationScope"/> 的封闭语义执行，不允许调用方自行解释。</para>
/// <para>所有权：缓存只持有 <see cref="SurfaceFace"/> 的引用，不释放像素；
/// 生产者必须交出此后不再变更的光栅帧。</para>
/// </summary>
public sealed class SurfaceFaceCache
{
    /// <summary>缓存键（目标 + 修订；修订已覆盖窗口/DPI/尺寸/材质/状态/背板/σ/配方/出口/写者/几何）。</summary>
    /// <param name="TargetKey">目标稳定键。</param>
    /// <param name="Revision">修订键。</param>
    public readonly record struct Key(string TargetKey, string Revision);

    private sealed class Entry
    {
        internal Entry(in SurfaceFace face, bool backdropDependent, bool needsBlur, long lastUsed)
        {
            Face = face;
            BackdropDependent = backdropDependent;
            NeedsBlur = needsBlur;
            LastUsed = lastUsed;
        }

        internal SurfaceFace Face { get; }
        internal bool BackdropDependent { get; }
        internal bool NeedsBlur { get; }
        internal long LastUsed { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<Key, Entry> _entries = new();
    // resize 期间「上一张已知正确」：仅 Geometry 失效写入；供呈现层在新面就绪前保留旧切片。
    private readonly Dictionary<string, Entry> _lastKnown = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private long _clock;
    private long _hits;
    private long _misses;
    private long _stored;
    private long _evictions;
    private long _invalidations;

    /// <summary>
    /// 建缓存。
    /// </summary>
    /// <param name="capacity">当前可命中条目的上限（默认 64；超出淘汰最久未用的一条）。</param>
    public SurfaceFaceCache(int capacity = 64) => _capacity = Math.Max(1, capacity);

    /// <summary>当前可命中的条目数。</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    /// <summary>命中次数。</summary>
    public long Hits => System.Threading.Interlocked.Read(ref _hits);

    /// <summary>未命中次数（首帧 / 修订变化 / 已失效 / 已淘汰）。</summary>
    public long Misses => System.Threading.Interlocked.Read(ref _misses);

    /// <summary>累计存入次数。</summary>
    public long Stored => System.Threading.Interlocked.Read(ref _stored);

    /// <summary>容量淘汰次数（不含失效淘汰）。</summary>
    public long Evictions => System.Threading.Interlocked.Read(ref _evictions);

    /// <summary>显式失效次数（每次 <see cref="Invalidate"/> 计 1）。</summary>
    public long Invalidations => System.Threading.Interlocked.Read(ref _invalidations);

    /// <summary>取一张已缓存的 face（命中时更新 LRU 时钟）。</summary>
    public bool TryGet(in Key key, out SurfaceFace face)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                face = default;
                System.Threading.Interlocked.Increment(ref _misses);
                return false;
            }

            entry.LastUsed = ++_clock;
            face = entry.Face;
        }

        System.Threading.Interlocked.Increment(ref _hits);
        return true;
    }

    /// <summary>
    /// 存入一张 face（同一目标的旧修订条目同时移除：它们已不可命中）。
    /// </summary>
    public void Store(in Key key, in SurfaceFace face, bool backdropDependent, bool needsBlur)
    {
        if (string.IsNullOrWhiteSpace(key.TargetKey) || string.IsNullOrWhiteSpace(key.Revision))
        {
            throw new ArgumentException("缓存键的 目标/修订 均不得为空", nameof(key));
        }

        lock (_gate)
        {
            RemoveOtherRevisionsOfTarget(key);
            _entries[key] = new Entry(face, backdropDependent, needsBlur, ++_clock);

            while (_entries.Count > _capacity)
            {
                if (!TryRemoveLeastRecentlyUsed(out _)) break;
                System.Threading.Interlocked.Increment(ref _evictions);
            }
        }

        System.Threading.Interlocked.Increment(ref _stored);
    }

    /// <summary>
    /// 按范围失效（语义唯一实现；见 <see cref="SurfaceInvalidationPolicy"/>）。
    /// </summary>
    public void Invalidate(SurfaceInvalidationScope scope)
    {
        lock (_gate)
        {
            System.Threading.Interlocked.Increment(ref _invalidations);

            if (!SurfaceInvalidationPolicy.EvictsFaces(scope)) return;

            if (SurfaceInvalidationPolicy.ClearsEverything(scope))
            {
                _entries.Clear();
                _lastKnown.Clear();
                return;
            }

            if ((scope & SurfaceInvalidationScope.Backdrop) != 0)
            {
                // 背板变化：几何同时变化则整清，否则只清依赖背板的面；旧背板面不得再作保留图。
                if ((scope & SurfaceInvalidationScope.Geometry) != 0) _entries.Clear();
                else RemoveWhere(entry => entry.BackdropDependent);

                _lastKnown.Clear();
                return;
            }

            if (SurfaceInvalidationPolicy.RetainsLastKnown(scope))
            {
                RememberLastKnown();
                _entries.Clear();
            }
        }
    }

    /// <summary>
    /// 取某目标的「上一张已知正确」face（resize 期间保留用；不参与修订命中，不得跨修订当命中）。
    /// </summary>
    public bool TryGetLastKnown(string targetKey, out SurfaceFace face)
    {
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(targetKey) && _lastKnown.TryGetValue(targetKey, out var entry))
            {
                face = entry.Face;
                return true;
            }
        }

        face = default;
        return false;
    }

    /// <summary>清空全部（含上一张已知正确；卸载/窗口关闭/测试）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lastKnown.Clear();
        }
    }

    private void RememberLastKnown()
    {
        foreach (var pair in _entries)
        {
            var key = pair.Key;
            var entry = pair.Value;
            if (_lastKnown.TryGetValue(key.TargetKey, out var existing) && existing.LastUsed >= entry.LastUsed) continue;
            _lastKnown[key.TargetKey] = entry;
        }
    }

    private void RemoveOtherRevisionsOfTarget(in Key key)
    {
        List<Key>? stale = null;
        foreach (var pair in _entries)
        {
            if (pair.Key.Equals(key)) continue;
            if (!string.Equals(pair.Key.TargetKey, key.TargetKey, StringComparison.Ordinal)) continue;
            (stale ??= new List<Key>()).Add(pair.Key);
        }

        if (stale is null) return;
        foreach (var item in stale) _entries.Remove(item);
    }

    private void RemoveWhere(Predicate<Entry> predicate)
    {
        List<Key>? doomed = null;
        foreach (var pair in _entries)
        {
            if (!predicate(pair.Value)) continue;
            (doomed ??= new List<Key>()).Add(pair.Key);
        }

        if (doomed is null) return;
        foreach (var item in doomed) _entries.Remove(item);
    }

    private bool TryRemoveLeastRecentlyUsed(out Key removed)
    {
        removed = default;
        var found = false;
        var oldest = long.MaxValue;
        foreach (var pair in _entries)
        {
            if (pair.Value.LastUsed >= oldest) continue;
            oldest = pair.Value.LastUsed;
            removed = pair.Key;
            found = true;
        }

        if (!found) return false;
        _entries.Remove(removed);
        return true;
    }
}
