#nullable enable

using System;
using System.Collections.Generic;

namespace Share.StateManagement;

/// <summary>
/// 有界重放缓存（通用件，线程安全）：键 → 判定；超容按最久未用淘汰（LRU），非整体清空。
/// <para>淘汰/移除回调在**锁外**触发：调用方常需同步删除持久行（I/O），持锁调用会让读写路径被 I/O 阻塞。</para>
/// </summary>
/// <typeparam name="TValue">判定值类型（如 decision 词）。</typeparam>
public sealed class BoundedReplayCache<TValue> where TValue : notnull
{
    private readonly Dictionary<string, TValue> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<string>> _nodes = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly object _gate = new();
    private readonly int _capacity;
    private readonly Action<string>? _onEvict;

    /// <param name="capacity">容量（&lt;1 ⇒ 1；超容淘汰最久未用）。</param>
    /// <param name="onEvict">条目被淘汰/移除时的回调（锁外执行；用于同步删除持久行等副产物）。</param>
    public BoundedReplayCache(int capacity = 4096, Action<string>? onEvict = null)
    {
        _capacity = capacity < 1 ? 1 : capacity;
        _onEvict = onEvict;
    }

    /// <summary>当前条目数。</summary>
    public int Count
    {
        get { lock (_gate) return _values.Count; }
    }

    /// <summary>容量（<see cref="Count"/> 超此值即淘汰最旧）。</summary>
    public int Capacity => _capacity;

    /// <summary>命中即刷新为最近使用；未命中返回 false。</summary>
    public bool TryGet(string? key, out TValue value)
    {
        value = default!;
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_gate)
        {
            if (!_values.TryGetValue(key, out value!)) return false;
            Touch(key);
            return true;
        }
    }

    /// <summary>写入/覆盖判定并刷新为最近使用（超容淘汰最旧）。</summary>
    public void Remember(string key, TValue value)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("重放键不能为空。", nameof(key));
        List<string>? evicted = null;
        lock (_gate)
        {
            _values[key] = value;
            Touch(key);
            while (_values.Count > _capacity && _order.First is { } oldest)
            {
                _order.RemoveFirst();
                _values.Remove(oldest.Value);
                _nodes.Remove(oldest.Value);
                (evicted ??= new List<string>()).Add(oldest.Value);
            }
        }

        InvokeEvicted(evicted);
    }

    /// <summary>按键移除（不存在 ⇒ false）；移除命中 ⇒ 触发淘汰回调。</summary>
    public bool Remove(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var removed = false;
        lock (_gate)
        {
            if (_values.Remove(key!))
            {
                if (_nodes.TryGetValue(key!, out var node)) _order.Remove(node);
                _nodes.Remove(key!);
                removed = true;
            }
        }

        if (removed) _onEvict?.Invoke(key!);
        return removed;
    }

    /// <summary>按谓词批量移除（前缀清理/裁剪）；每个被移除键都触发一次淘汰回调（锁外）。</summary>
    public void RemoveWhere(Func<string, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        List<string>? removed = null;
        lock (_gate)
        {
            foreach (var key in _values.Keys)
            {
                if (!predicate(key)) continue;
                (removed ??= new List<string>()).Add(key);
            }

            if (removed is null) return;
            foreach (var key in removed)
            {
                _values.Remove(key);
                if (_nodes.TryGetValue(key, out var node)) _order.Remove(node);
                _nodes.Remove(key);
            }
        }

        InvokeEvicted(removed);
    }

    /// <summary>清空（测试/换代语义）；每个条目都触发一次淘汰回调（锁外）。</summary>
    public void Clear()
    {
        List<string>? removed;
        lock (_gate)
        {
            if (_values.Count == 0) return;
            removed = new List<string>(_values.Keys);
            _values.Clear();
            _nodes.Clear();
            _order.Clear();
        }

        InvokeEvicted(removed);
    }

    private void InvokeEvicted(List<string>? keys)
    {
        if (keys is null || _onEvict is null) return;
        foreach (var key in keys) _onEvict(key);
    }

    private void Touch(string key)
    {
        if (_nodes.TryGetValue(key, out var node)) _order.Remove(node);
        _nodes[key] = _order.AddLast(key);
    }
}

