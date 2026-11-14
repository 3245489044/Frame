namespace Modules.Hardware.Graphics;

/// <summary>
/// 保留容量声明：字节预算、条目上限、退役区预算与退役下限。
/// <para>数值一律由宿主显式给出（本工程不内置业务数字）；<see cref="ByteBudget"/> 为 0 表示
/// 只按条目上限淘汰，退役区预算为 0 表示退役项只受 <see cref="RetiredFloor"/> 约束。</para>
/// </summary>
public readonly record struct FrameRetentionOptions(
    long ByteBudget,
    int EntryLimit,
    long RetiredByteBudget,
    int RetiredFloor = 2);

/// <summary>
/// 键值保留表：容量（字节 + 条目）+ 淘汰（LRU，单张超预算时独占）+ 代际延迟释放（退役区）。
/// <para>本类型是「保留与淘汰」的唯一写者：容量判定、淘汰顺序、退役释放时机都只在这里；
/// 调用方只给代价（<c>costOf</c>）与键值，不得在外部再攒第二套容量计数。</para>
/// <para>与 <see cref="IGpuMemoryBudget"/> 分工：预算回答「能不能预留」，本类型回答「留哪几份」；
/// 与 <see cref="GpuRetirement"/> 分工：那按提交代际等栅栏，这里按淘汰代际等一次使用周期。</para>
/// <para>线程安全；实例态。</para>
/// </summary>
/// <typeparam name="TKey">键（通常为「域|内容 token」）。</typeparam>
/// <typeparam name="TValue">值（必须可释放，淘汰即释放）。</typeparam>
public sealed class FrameRetention<TKey, TValue> : IDisposable
    where TKey : notnull
    where TValue : class, IDisposable
{
    private sealed class Entry
    {
        public required TKey Key { get; init; }
        public required TValue Value { get; init; }
        public long Bytes { get; init; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _map;
    private readonly LinkedList<Entry> _order = new();
    private readonly List<(TValue Value, long Bytes)> _retired = new();
    private readonly Func<TValue, long> _costOf;
    private readonly long _retiredByteBudget;
    private readonly int _retiredFloor;

    private long _bytes;
    private long _retiredBytes;
    private long _hits;
    private long _evictions;
    private long _rejections;
    private long _peakBytes;
    private long _byteBudget;
    private int _entryLimit;
    private bool _disposed;

    /// <summary>构造保留表。</summary>
    /// <param name="options">容量声明。</param>
    /// <param name="costOf">单项代价（字节）；返回值必须稳定（同一实例恒定）。</param>
    /// <param name="comparer">键比较器（默认序数比较）。</param>
    public FrameRetention(
        FrameRetentionOptions options, Func<TValue, long> costOf, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(costOf);
        if (options.EntryLimit < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "条目上限不能为负");

        _costOf = costOf;
        _byteBudget = Math.Max(0, options.ByteBudget);
        _entryLimit = Math.Max(0, options.EntryLimit);
        _retiredByteBudget = Math.Max(0, options.RetiredByteBudget);
        _retiredFloor = Math.Max(0, options.RetiredFloor);
        _map = new Dictionary<TKey, LinkedListNode<Entry>>(comparer ?? EqualityComparer<TKey>.Default);
    }

    /// <summary>活体字节预算（0 = 不按字节淘汰）。可写：宿主/测试按同一口径调整。</summary>
    public long ByteBudget
    {
        get { lock (_gate) return _byteBudget; }
        set { lock (_gate) _byteBudget = Math.Max(0, value); }
    }

    /// <summary>活体条目上限（0 = 不按条目淘汰）。</summary>
    public int EntryLimit
    {
        get { lock (_gate) return _entryLimit; }
        set { lock (_gate) _entryLimit = Math.Max(0, value); }
    }

    /// <summary>活体条数。</summary>
    public int Count { get { lock (_gate) return _map.Count; } }

    /// <summary>活体字节。</summary>
    public long Bytes { get { lock (_gate) return _bytes; } }

    /// <summary>退役区字节（延迟释放窗口内的常驻量）。</summary>
    public long RetiredBytes { get { lock (_gate) return _retiredBytes; } }

    /// <summary>退役区条数。</summary>
    public int RetiredCount { get { lock (_gate) return _retired.Count; } }

    /// <summary>命中次数（读取命中 + 同键写入取首份）。</summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>因容量被淘汰的条数（累计）。</summary>
    public long Evictions => Interlocked.Read(ref _evictions);

    /// <summary>单项就超预算、迫使其余项全部让位的次数（累计）。</summary>
    public long Rejections => Interlocked.Read(ref _rejections);

    /// <summary>活体字节峰值（<see cref="Clear"/> 重置）。</summary>
    public long PeakBytes => Interlocked.Read(ref _peakBytes);

    /// <summary>读取命中（命中即抬升 LRU）。</summary>
    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var node))
            {
                value = null!;
                return false;
            }

            Touch(node);
            Interlocked.Increment(ref _hits);
            value = node.Value.Value;
            return true;
        }
    }

    /// <summary>
    /// 写入一项（唯一写者）：先按容量淘汰，再把本项入表并更新峰值。
    /// <para>同键已存在 ⇒ 保留首份、释放传入副本（缓存所有权唯一），并计一次命中。</para>
    /// <para>单项代价超过字节预算 ⇒ 其余项全部让位，让它独占（否则大项永远进不来、每拍重做更贵）。</para>
    /// </summary>
    public TValue Add(TKey key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            ThrowIfDisposed();
            long bytes = _costOf(value);

            if (_map.TryGetValue(key, out var existing))
            {
                // 同一键可能被并发写入：以首个命中为准，后者释放自己的副本。
                value.Dispose();
                Touch(existing);
                Interlocked.Increment(ref _hits);
                return existing.Value.Value;
            }

            bool oversized = _byteBudget > 0 && bytes > _byteBudget;
            if (oversized && _map.Count > 0)
                Interlocked.Increment(ref _rejections);

            while (_order.First is { } oldest
                   && (oversized
                       || (_entryLimit > 0 && _map.Count >= _entryLimit)
                       || (_byteBudget > 0 && _map.Count > 0 && _bytes + bytes > _byteBudget)))
            {
                _order.RemoveFirst();
                if (!_map.Remove(oldest.Value.Key)) continue;
                _bytes -= oldest.Value.Bytes;
                Retire(oldest.Value.Value, oldest.Value.Bytes);
                Interlocked.Increment(ref _evictions);
            }

            var node = _order.AddLast(new Entry { Key = key, Value = value, Bytes = bytes });
            _map[key] = node;
            _bytes += bytes;

            var peak = Interlocked.Read(ref _peakBytes);
            if (_bytes > peak) Interlocked.Exchange(ref _peakBytes, _bytes);
            return value;
        }
    }

    /// <summary>
    /// 清空活体：本代转入退役区（不立即释放），并释放已有退役项。
    /// <para>换肤/换档/测试用；语义是「等一次使用周期再释放」，不是立即销毁。</para>
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ReleaseRetired();
            foreach (var entry in _order)
            {
                // 本代整体转退役区：不做退役区字节约束（与旧 ClearCache 一致，下一次写入时才按预算释放）。
                _retired.Add((entry.Value, entry.Bytes));
                _retiredBytes += entry.Bytes;
            }

            _order.Clear();
            _map.Clear();
            _bytes = 0;
            Interlocked.Exchange(ref _peakBytes, 0);
        }
    }

    /// <summary>释放退役区（生命周期出口：必须在所有读者停止后调用）。</summary>
    public void Reclaim()
    {
        lock (_gate)
        {
            ReleaseRetired();
        }
    }

    /// <summary>释放活体与退役区（终局出口）。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var entry in _order) entry.Value.Dispose();
            _order.Clear();
            _map.Clear();
            _bytes = 0;
            ReleaseRetired();
        }
    }

    private void Retire(TValue value, long bytes)
    {
        _retired.Add((value, bytes));
        _retiredBytes += bytes;

        // 退役区：延迟一代释放（避免绘制中释放），但仍受字节约束；下限保证至少跨一次淘汰周期。
        while (_retired.Count > _retiredFloor && _retiredBytes > _retiredByteBudget)
        {
            var oldest = _retired[0];
            _retired.RemoveAt(0);
            _retiredBytes -= oldest.Bytes;
            oldest.Value.Dispose();
        }
    }

    private void ReleaseRetired()
    {
        foreach (var entry in _retired) entry.Value.Dispose();
        _retired.Clear();
        _retiredBytes = 0;
    }

    private void Touch(LinkedListNode<Entry> node)
    {
        if (ReferenceEquals(node, _order.Last)) return;
        _order.Remove(node);
        _order.AddLast(node);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(GetType().Name);
    }
}
