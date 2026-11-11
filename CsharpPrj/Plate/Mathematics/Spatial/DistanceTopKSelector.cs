namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 候选块的距离键：Top-K 选择与排序的唯一载荷。
/// <para>只保留坐标与块心距离；包围盒/中心由坐标按 chunkSize 派生，不进缓冲——
/// 15 万量级的候选缓冲因此降到 16 B/项（直方图两次扫描的带宽是选片成本的主体）。</para>
/// <para>序是<b>全序</b>：<see cref="Distance"/> 升序，相等时按 <see cref="Key"/> 升序。
/// 次键不是锦上添花：旧比较器只比距离，等距成员由不稳定的 <c>List.Sort</c> 任意选取，
/// 第 K 名边界会换人（同批块反复 Enter/Leave）。</para>
/// </summary>
public readonly struct DistanceCandidate : IComparable<DistanceCandidate>
{
    public readonly ChunkCoord Coord;
    public readonly float Distance;

    public DistanceCandidate(in ChunkCoord coord, float distance)
    {
        Coord = coord;
        Distance = distance;
    }

    /// <summary>分块键（21 位/轴打包，全局唯一）：等距时的次键。</summary>
    public long Key => Coord.Key;

    public int CompareTo(DistanceCandidate other)
    {
        int byDistance = Distance.CompareTo(other.Distance);
        return byDistance != 0 ? byDistance : Key.CompareTo(other.Key);
    }
}

/// <summary>
/// 有界 Top-K 选择器：按 <see cref="DistanceCandidate"/> 的全序取最小的 K 项，升序输出。
/// <para><b>算法</b>：对 <c>[minDistance, maxDistance]</c> 做定数桶直方图（默认 4096 桶），
/// 前缀扫描定位「第 K 名所在桶」；比它近的桶整段收入，只对该桶（含所有与第 K 名等距的并列项）
/// 排序补齐，最后对 K 项排序输出。因为桶号是距离的单调函数、等距项必落同桶，
/// 结果与「全排序后取前 K」逐项一致，而比较次数从 <c>n·log₂n</c> 降到
/// <c>n + K·log₂K + b·log₂b</c>（b = 边界桶大小，实测远小于 K）。</para>
/// <para><b>可复用</b>：桶计数、边界暂存与输出缓冲都是实例字段，稳态选择零分配；
/// 调用方只需传入候选缓冲与它的距离极值（收集时顺手维护，避免多扫一遍）。</para>
/// </summary>
public sealed class DistanceTopKSelector
{
    /// <summary>默认桶数：15 万项 / 4096 ≈ 37 项/桶，边界桶只需小规模排序。</summary>
    public const int DefaultBucketCount = 4096;

    private readonly int[] _bucketCounts;
    private DistanceCandidate[] _top = new DistanceCandidate[16];
    private DistanceCandidate[] _boundary = new DistanceCandidate[16];

    public DistanceTopKSelector(int bucketCount = DefaultBucketCount)
    {
        if (bucketCount < 1) throw new ArgumentOutOfRangeException(nameof(bucketCount));
        _bucketCounts = new int[bucketCount];
    }

    /// <summary>
    /// 从 <paramref name="items"/> 的前 <paramref name="count"/> 项选出全序最小的 <paramref name="maxTake"/> 项。
    /// </summary>
    /// <param name="minDistance"><paramref name="items"/> 中的真实最小距离（定标桶宽，必须准确）。</param>
    /// <param name="maxDistance"><paramref name="items"/> 中的真实最大距离（同上）。</param>
    /// <returns>升序结果；取全部时返回 <paramref name="items"/> 自身（原地排序），否则返回内部缓冲。
    /// 两者都在下一次调用前有效。</returns>
    public ReadOnlySpan<DistanceCandidate> Select(
        DistanceCandidate[] items, int count, int maxTake, float minDistance, float maxDistance)
    {
        if (items == null) throw new ArgumentNullException(nameof(items));
        if ((uint)count > (uint)items.Length) throw new ArgumentOutOfRangeException(nameof(count));

        int take = maxTake >= count ? count : Math.Max(0, maxTake);
        if (take <= 0)
            return ReadOnlySpan<DistanceCandidate>.Empty;

        if (take == count)
        {
            // 配额不小于候选数：没有任何截断，与旧实现同路（全排序）。
            Array.Sort(items, 0, count);
            return new ReadOnlySpan<DistanceCandidate>(items, 0, count);
        }

        EnsureTopCapacity(take);

        // 全部等距时距离维度无法再分桶，退化为按全序（此时只有 Key 有效）排序。
        if (!(maxDistance > minDistance))
        {
            Array.Sort(items, 0, count);
            Array.Copy(items, _top, take);
            return new ReadOnlySpan<DistanceCandidate>(_top, 0, take);
        }

        int buckets = _bucketCounts.Length;
        double scale = (buckets - 1) / ((double)maxDistance - minDistance);
        Array.Clear(_bucketCounts);

        // 1) 直方图：n 次自增，无比较。
        for (int i = 0; i < count; i++)
            _bucketCounts[BucketOf(items[i].Distance, minDistance, scale, buckets)]++;

        // 2) 前缀扫描：第 take 名落在哪个桶。
        int boundaryBucket = 0;
        int nearer = 0;
        for (; boundaryBucket < buckets; boundaryBucket++)
        {
            int inBucket = _bucketCounts[boundaryBucket];
            if (nearer + inBucket >= take) break;
            nearer += inBucket;
        }

        if (boundaryBucket >= buckets)
        {
            // 前置条件被破坏（距离极值不准确）时的保底：仍返回正确结果，不静默截错。
            Array.Sort(items, 0, count);
            Array.Copy(items, _top, take);
            return new ReadOnlySpan<DistanceCandidate>(_top, 0, take);
        }

        // 3) 收集：更近的桶整段收入（桶号严格小于边界桶 ⇒ 距离严格更小），边界桶单独暂存。
        EnsureBoundaryCapacity(_bucketCounts[boundaryBucket]);
        int kept = 0, staged = 0;
        for (int i = 0; i < count; i++)
        {
            int bucket = BucketOf(items[i].Distance, minDistance, scale, buckets);
            if (bucket < boundaryBucket)
                _top[kept++] = items[i];
            else if (bucket == boundaryBucket)
                _boundary[staged++] = items[i];
        }

        // 4) 边界桶按全序排序后补齐：它含所有与第 take 名等距的项，由 Key 定序（确定性）。
        Array.Sort(_boundary, 0, staged);
        int need = take - kept;
        if (need > staged) need = staged;
        for (int i = 0; i < need; i++)
            _top[kept + i] = _boundary[i];

        // 5) 输出升序：只排 take 项（n log n → K log K）。
        Array.Sort(_top, 0, take);

        return new ReadOnlySpan<DistanceCandidate>(_top, 0, take);
    }

    /// <summary>距离 → 桶号。截断取整对距离单调非减，且等距必同桶（边界并列项不会被拆开）。</summary>
    private static int BucketOf(float distance, float minDistance, double scale, int buckets)
    {
        double position = (distance - minDistance) * scale;
        int bucket = (int)position;
        if (bucket < 0) return 0;
        return bucket >= buckets ? buckets - 1 : bucket;
    }

    private void EnsureTopCapacity(int capacity)
    {
        if (_top.Length >= capacity) return;
        int size = _top.Length;
        while (size < capacity) size *= 2;
        _top = new DistanceCandidate[size];
    }

    private void EnsureBoundaryCapacity(int capacity)
    {
        if (_boundary.Length >= capacity) return;
        int size = _boundary.Length;
        while (size < capacity) size *= 2;
        _boundary = new DistanceCandidate[size];
    }
}
