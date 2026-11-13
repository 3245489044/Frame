using MathematicalAlgorithms.Noise;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// L1 高度瓦片缓存：按水平瓦片缓存「可能产生可见面」的 <see cref="HeightSpanSet"/>，按公式签名失效。
/// <ul>
///   <li>纯派生视图：不拥有世界内容，唯一真源仍是 <see cref="TerrainHeightModel"/>。</li>
///   <li>世界不变 ⇒ 命中；换 seed/地形参数 ⇒ 签名变化 ⇒ 整表失效（懒重建）。</li>
///   <li>瓦片粒度固定为模板常数，不做逐体素缓存（避免 <c>10¹⁴</c> 级条目）。</li>
///   <li>缓存的是<b>分层区间集</b>而不是单区间：包络会把地表壳与洞穴交界之间的几百米实心岩层
///       一并算成候选（每列 484 层）。候选域由 <see cref="QuerySet"/> 逐段给出。</li>
/// </ul>
/// </summary>
public sealed class TerrainHeightTiles
{
    private sealed class Entry
    {
        public long Signature;
        public HeightSpanSet Set;
        public LinkedListNode<long> Node = null!;
    }

    // 覆盖 16 m 半径的 chunk 对齐瓦片（101×101 ≈ 1.0 万）仍远小于上限；上限只防极端半径把内存撑爆。
    private const int DefaultMaxResidentTiles = 32768;

    private readonly TerrainHeightModel _model;
    private readonly int _tileSize;
    private readonly int _margin;
    private readonly int _maxResidentTiles;
    private readonly Dictionary<long, Entry> _tiles = new();
    /// <summary>最后访问序（头 = 最久未用）：超过容量按项淘汰，不整表清空。</summary>
    private readonly LinkedList<long> _order = new();

    /// <summary>
    /// 瓦片边长与余量（cm）。<paramref name="tileSizeCm"/> ≤ 0 取模型米当量；<paramref name="marginCm"/> 传 0 表示
    /// 「与直算同值、不留余量」，传负数取模型米当量。
    /// <para>把 <paramref name="tileSizeCm"/> 设为 chunkSize 即「按 chunk 对齐」：一个 chunk footprint 恰好命中一个瓦片，
    /// 查询值与逐 chunk 直算完全一致，但只算一次。</para>
    /// <para><paramref name="maxResidentTiles"/> 是逐项 LRU 淘汰的条目上限（不再用「到上限整表清空」）。</para>
    /// </summary>
    public TerrainHeightTiles(
        TerrainHeightModel model, int tileSizeCm = 0, int marginCm = -1,
        int maxResidentTiles = DefaultMaxResidentTiles)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        if (maxResidentTiles <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResidentTiles), "瓦片容量必须为正");
        _tileSize = tileSizeCm > 0 ? tileSizeCm : model.UnitsPerMeter;
        _margin = marginCm >= 0 ? marginCm : model.UnitsPerMeter;
        _maxResidentTiles = maxResidentTiles;
    }

    public int TileSize => _tileSize;
    public int ResidentTiles => _tiles.Count;
    public long Hits { get; private set; }
    public long Misses { get; private set; }

    /// <summary>因超过 <see cref="MaxResidentTiles"/> 而逐项淘汰的瓦片数（只增，可见的回收出口）。</summary>
    public long Evictions { get; private set; }

    /// <summary>逐项淘汰的容量上限。</summary>
    public int MaxResidentTiles => _maxResidentTiles;

    /// <summary>footprint → 高度包络（跨多个瓦片时取各瓦片集合的并集包络）。</summary>
    /// <remarks>
    /// 本层不做计时：计时是观测关注点，由调用方（内核 <c>QueryHeightRange</c>）统一埋点，
    /// 避免同一组输入因缓存状态不同而在纯派生视图里产生第二种耗时口径。
    /// </remarks>
    public HeightSpan Query(int minX, int minZ, int maxX, int maxZ) =>
        QuerySet(minX, minZ, maxX, maxZ).Envelope;

    /// <summary>footprint → 高度区间集（跨多个瓦片时逐段求并）。候选域应以此为准，而不是 <see cref="Query"/> 的包络。</summary>
    public HeightSpanSet QuerySet(int minX, int minZ, int maxX, int maxZ)
    {
        int x0 = Math.Min(minX, maxX), x1 = Math.Max(minX, maxX);
        int z0 = Math.Min(minZ, maxZ), z1 = Math.Max(minZ, maxZ);
        int tx0 = (int)MathF.Floor(x0 / (float)_tileSize);
        int tx1 = (int)MathF.Floor(x1 / (float)_tileSize);
        int tz0 = (int)MathF.Floor(z0 / (float)_tileSize);
        int tz1 = (int)MathF.Floor(z1 / (float)_tileSize);

        var set = HeightSpanSet.Empty;
        for (int tz = tz0; tz <= tz1; tz++)
        for (int tx = tx0; tx <= tx1; tx++)
            set.Union(Tile(tx, tz));
        return set;
    }

    private HeightSpanSet Tile(int tileX, int tileZ)
    {
        long key = ChunkSpace.ChunkKey(tileX, 0, tileZ);
        if (_tiles.TryGetValue(key, out var entry))
        {
            if (entry.Signature == _model.Signature)
            {
                Hits++;
                Touch(entry);
                return entry.Set;
            }

            // 换 seed/地形参数：该瓦片原地重建，LRU 位置随本次访问刷新。
            var rebuilt = Evaluate(tileX, tileZ);
            Misses++;
            entry.Signature = _model.Signature;
            entry.Set = rebuilt;
            Touch(entry);
            return rebuilt;
        }

        // 段集合口径只在 TerrainHeightModel.SurfaceSpanSetCore 定义一次（格极值 → SpanOf → 内容段）；
        // 本层只做按瓦片的缓存与逐段并集，不再有第二套柱高采样。
        var set = Evaluate(tileX, tileZ);

        Misses++;
        while (_tiles.Count >= _maxResidentTiles)
            EvictOldest();

        _tiles[key] = new Entry
        {
            Signature = _model.Signature,
            Set = set,
            Node = _order.AddLast(key),
        };
        return set;
    }

    private HeightSpanSet Evaluate(int tileX, int tileZ)
    {
        int x0 = tileX * _tileSize;
        int z0 = tileZ * _tileSize;
        return _model.SurfaceSpanSetBatch(x0, z0, x0 + _tileSize - 1, z0 + _tileSize - 1, _margin);
    }

    private void Touch(Entry entry)
    {
        _order.Remove(entry.Node);
        _order.AddLast(entry.Node);
    }

    /// <summary>按最后访问序淘汰最旧的一项（逐项回收；整表清空会让所有热瓦片同时失效）。</summary>
    private void EvictOldest()
    {
        var oldest = _order.First;
        if (oldest is null) return;

        _order.RemoveFirst();
        _tiles.Remove(oldest.Value);
        Evictions++;
    }

    /// <summary>
    /// 只清表，<b>不重置</b> <see cref="Hits"/>/<see cref="Misses"/>：内核按前后差读这两个计数，
    /// 归零会让该拍差分变负（指标失真）。需要归零请显式调用 <see cref="ResetDiagnostics"/>。
    /// </summary>
    public void Clear()
    {
        _tiles.Clear();
        _order.Clear();
    }

    /// <summary>显式重置诊断计数（换世界/重建瓦片后的采样窗口边界由调用方自己处理）。</summary>
    public void ResetDiagnostics()
    {
        Hits = 0;
        Misses = 0;
    }
}
