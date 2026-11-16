#nullable enable

using System;
using System.Collections.Generic;

namespace Strategy.SurfaceHosting.Caching;

/// <summary>
/// 键化增量缓存端口（载体无关）：脏集 / 全量标记 / 变更投影 / 零封送判据。
/// <para>为什么要有接口：调用方（采集体）只应依赖「增量语义」，而不是某个窗口缓存实现；
/// 判定式（<see cref="CanSkip"/>）冻结为
/// <c>!full &amp;&amp; hasResult &amp;&amp; dirty.Count == 0</c>，不得在调用点重写。</para>
/// </summary>
public interface IKeyedChangeCache<TKey, TValue> where TKey : notnull where TValue : class
{
    /// <summary>上一次采集真正做换算的控件数（写入点仅采集体）。</summary>
    int LastComputed { get; }

    /// <summary>记录本次采集实际重算的控件数。</summary>
    void NoteComputed(int count);

    /// <summary>标脏一个键（UI 线程）。</summary>
    void MarkDirty(TKey key);

    /// <summary>开始一次采集通道：清空派生投影。</summary>
    void BeginPass();

    /// <summary>本次通道的变更投影。</summary>
    ChangeProjection Projection { get; }

    /// <summary>强制全量（窗口几何/DPI 变化）。</summary>
    void MarkFull();

    /// <summary>零封送判据：无脏 + 无全量 + 上次有结果。</summary>
    bool CanSkip { get; }

    /// <summary>是否处于全量态。</summary>
    bool IsFull { get; }

    /// <summary>脏键数。</summary>
    int DirtyCount { get; }

    /// <summary>取缓存值；全量态或该键已脏 ⇒ null（调用方重算）。</summary>
    TValue? Reuse(TKey key);

    /// <summary>存缓存值，并把它记入本次通道的「已变化」投影。</summary>
    void Store(TKey key, TValue value);

    /// <summary>丢弃该键缓存（视口不可用/不再存活），并记入「已消失」投影。</summary>
    void Forget(TKey key);

    /// <summary>结束一次采集：清脏/清全量，剔除本次未存活的条目；无结果时保留脏与全量标记。</summary>
    void Complete(IReadOnlyCollection<TKey>? live, bool hasResult);
}

/// <summary>
/// 键化增量缓存的**唯一实现**：把「每帧对全表换算」收敛为「只算脏键」。
/// <para>零载体依赖（无 WinForms/Surface 类型），键与值由调用方泛型实例化；
/// 投影键（字符串）由构造函数注入的选择器从值上取出，避免框架层认识领域类型。</para>
/// <para>线程：改写只在目标线程（控件事件/装配/采集体内），刷新线程只读 <see cref="CanSkip"/>。</para>
/// </summary>
public sealed class KeyedChangeCache<TKey, TValue> : IKeyedChangeCache<TKey, TValue>
    where TKey : notnull
    where TValue : class
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, TValue> _values = new();
    private readonly HashSet<TKey> _dirty = new();
    private readonly HashSet<string> _changedKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _removedKeys = new(StringComparer.Ordinal);
    private readonly Func<TValue, string> _projectionKey;

    private bool _full = true;
    private bool _hasResult;
    private int _lastComputed;

    /// <param name="projectionKey">从值取「投影键」（变更投影里出现的键，通常 = 领域键/卡键）。</param>
    public KeyedChangeCache(Func<TValue, string> projectionKey)
        => _projectionKey = projectionKey ?? throw new ArgumentNullException(nameof(projectionKey));

    /// <inheritdoc />
    public int LastComputed
    {
        get { lock (_gate) return _lastComputed; }
    }

    /// <inheritdoc />
    public void NoteComputed(int count)
    {
        lock (_gate) _lastComputed = count;
    }

    /// <inheritdoc />
    public void MarkDirty(TKey key)
    {
        lock (_gate) _dirty.Add(key);
    }

    /// <inheritdoc />
    public void BeginPass()
    {
        lock (_gate)
        {
            _changedKeys.Clear();
            _removedKeys.Clear();
            _lastComputed = 0;
        }
    }

    /// <inheritdoc />
    public ChangeProjection Projection
    {
        get
        {
            lock (_gate)
            {
                if (_full) return ChangeProjection.Full;
                return new ChangeProjection(
                    false,
                    new List<string>(_changedKeys),
                    new List<string>(_removedKeys));
            }
        }
    }

    /// <inheritdoc />
    public void MarkFull()
    {
        lock (_gate) _full = true;
    }

    /// <inheritdoc />
    public bool CanSkip
    {
        get { lock (_gate) return !_full && _hasResult && _dirty.Count == 0; }
    }

    /// <inheritdoc />
    public bool IsFull
    {
        get { lock (_gate) return _full; }
    }

    /// <inheritdoc />
    public int DirtyCount
    {
        get { lock (_gate) return _dirty.Count; }
    }

    /// <inheritdoc />
    public TValue? Reuse(TKey key)
    {
        lock (_gate)
        {
            if (_full || _dirty.Contains(key)) return null;
            return _values.TryGetValue(key, out var value) ? value : null;
        }
    }

    /// <inheritdoc />
    public void Store(TKey key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            _values[key] = value;
            // 只有脏键/新键才会走到 Store，因此这里落键即「本次通道该键变化」。
            var projectionKey = _projectionKey(value);
            _changedKeys.Add(projectionKey);
            _removedKeys.Remove(projectionKey);
        }
    }

    /// <inheritdoc />
    public void Forget(TKey key)
    {
        lock (_gate)
        {
            if (_values.Remove(key, out var value))
            {
                var projectionKey = _projectionKey(value);
                _changedKeys.Remove(projectionKey);
                _removedKeys.Add(projectionKey);
            }

            _dirty.Remove(key);
        }
    }

    /// <inheritdoc />
    public void Complete(IReadOnlyCollection<TKey>? live, bool hasResult)
    {
        lock (_gate)
        {
            if (!hasResult)
            {
                // 采集无结果（宿主未就位/整窗不可见）：保留脏与全量标记，下一拍重试，禁止假绿复用空帧。
                _values.Clear();
                _changedKeys.Clear();
                _removedKeys.Clear();
                _full = true;
                _hasResult = false;
                return;
            }

            if (live is not null)
            {
                List<TKey>? stale = null;
                foreach (var key in _values.Keys)
                {
                    if (!Contains(live, key)) (stale ??= new List<TKey>()).Add(key);
                }

                if (stale is not null)
                {
                    foreach (var key in stale)
                    {
                        var value = _values[key];
                        _values.Remove(key);
                        var projectionKey = _projectionKey(value);
                        _changedKeys.Remove(projectionKey);
                        _removedKeys.Add(projectionKey);
                    }
                }
            }

            _dirty.Clear();
            _full = false;
            _hasResult = true;
        }
    }

    private static bool Contains(IReadOnlyCollection<TKey> live, TKey key)
    {
        // HashSet/List 两种实参都覆盖：HashSet 直接命中，其它按线性判等（存活集通常很小）。
        return live switch
        {
            ISet<TKey> set => set.Contains(key),
            ICollection<TKey> collection => collection.Contains(key),
            _ => ContainsLinear(live, key),
        };
    }

    private static bool ContainsLinear(IReadOnlyCollection<TKey> live, TKey key)
    {
        foreach (var item in live)
        {
            if (EqualityComparer<TKey>.Default.Equals(item, key)) return true;
        }

        return false;
    }
}
