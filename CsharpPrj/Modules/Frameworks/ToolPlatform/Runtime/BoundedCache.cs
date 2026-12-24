using System;
using System.Collections.Generic;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 有容量上限的进程内缓存：按最近访问淘汰，线程安全；禁止裸 Dictionary 无限增长或缓存键漏参。
/// </summary>
public sealed class BoundedCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, (TValue Value, long Stamp)> _entries;
    private readonly object _gate = new();
    private long _clock;

    public BoundedCache(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _entries = new Dictionary<TKey, (TValue Value, long Stamp)>(capacity);
    }

    public int Capacity => _capacity;

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                _entries[key] = (entry.Value, ++_clock);
                value = entry.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        lock (_gate)
        {
            _entries[key] = (value, ++_clock);
            while (_entries.Count > _capacity)
            {
                var found = false;
                var oldestKey = default(TKey);
                var oldestStamp = long.MaxValue;
                foreach (var pair in _entries)
                {
                    if (pair.Value.Stamp >= oldestStamp) continue;
                    oldestStamp = pair.Value.Stamp;
                    oldestKey = pair.Key;
                    found = true;
                }
                if (!found) break;
                _entries.Remove(oldestKey!);
            }
        }
    }

    public void Remove(TKey key)
    {
        lock (_gate) _entries.Remove(key);
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }
}
