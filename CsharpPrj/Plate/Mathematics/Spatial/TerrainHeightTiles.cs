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
    }

    // 覆盖 16 m 半径的 chunk 对齐瓦片（101×101 ≈ 1.0 万）仍远小于上限；上限只防极端半径把内存撑爆。
    private const int MaxResidentTiles = 32768;

    private readonly TerrainHeightModel _model;
    private readonly int _tileSize;
    private readonly int _margin;
    private readonly Dictionary<long, Entry> _tiles = new();

    /// <summary>
    /// 瓦片边长与余量（cm）。<paramref name="tileSizeCm"/> ≤ 0 取模型米当量；<paramref name="marginCm"/> 传 0 表示
    /// 「与直算同值、不留余量」，传负数取模型米当量。
    /// <para>把 <paramref name="tileSizeCm"/> 设为 chunkSize 即「按 chunk 对齐」：一个 chunk footprint 恰好命中一个瓦片，
    /// 查询值与逐 chunk 直算完全一致，但只算一次。</para>
    /// </summary>
    public TerrainHeightTiles(TerrainHeightModel model, int tileSizeCm = 0, int marginCm = -1)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _tileSize = tileSizeCm > 0 ? tileSizeCm : model.UnitsPerMeter;
        _margin = marginCm >= 0 ? marginCm : model.UnitsPerMeter;
    }

    public int TileSize => _tileSize;
    public int ResidentTiles => _tiles.Count;
    public long Hits { get; private set; }
    public long Misses { get; private set; }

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
        if (_tiles.TryGetValue(key, out var entry) && entry.Signature == _model.Signature)
        {
            Hits++;
            return entry.Set;
        }

        if (_tiles.Count > MaxResidentTiles)
            _tiles.Clear();

        int x0 = tileX * _tileSize;
        int z0 = tileZ * _tileSize;
        // 批量路径：柱高采样由 TerrainHeightBatchEvaluator 的 stride 批量求值完成（逐位同值）。
        var set = _model.SurfaceSpanSetBatch(x0, z0, x0 + _tileSize - 1, z0 + _tileSize - 1, _margin);

        Misses++;
        _tiles[key] = new Entry { Signature = _model.Signature, Set = set };
        return set;
    }

    public void Clear()
    {
        _tiles.Clear();
        Hits = 0;
        Misses = 0;
    }
}
