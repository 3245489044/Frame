using MathematicalAlgorithms.Noise;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 地表带宽策略：把「海平面 / 土壤厚度 / 地表以上可见余量」收成一个具名值。
/// <para>段集合的形状只由本结构决定：CPU 段查询与 GPU 探针回传的极值走同一个 <see cref="HeightFieldMatrix.SpanOf"/>。</para>
/// </summary>
public readonly record struct HeightBandPolicy(int SeaLevelCm, int SoilDepthCm, int SurfaceExtraAboveCm);

/// <summary>
/// 2D 高度标量场（瓦片矩阵）：高度 H(x,z) 的唯一表示、采样与段集合查询入口。
/// <ul>
///   <li><b>表示</b>：规则水平格（边长 <see cref="CellSizeCm"/>，缺省取地表量子），按 <see cref="TileCells"/>² 格分瓦片懒求值 + LRU 驻留。</li>
///   <li><b>采样</b>：格索引换算、边界夹取、双线性只有本文件这一份；<see cref="Sample"/> 与 GPU 侧 <c>SampleFromBlock</c> 逐式同序。</li>
///   <li><b>段集合</b>：footprint 覆盖的格极值 + <see cref="SpanOf"/> 的带宽策略，是候选域高度段的唯一乘法点。</li>
///   <li><b>真源</b>：格值来自构造期注入的列高函数（CPU <c>TerrainHeightModel.HeightCm</c>），本类不持有第二套高度公式。</li>
/// </ul>
/// </summary>
public sealed class HeightFieldMatrix
{
    /// <summary>缺省格边长 = 地表量子：格内双线性误差远小于量子/2，是「不可见」判据的取值依据。</summary>
    public const int DefaultCellSizeCm = TerrainConstants.SurfaceQuantumCm;

    /// <summary>每瓦片每轴格数（16 → 256 格/瓦片，与 chunk 尺寸同阶）。</summary>
    public const int TileCells = 16;

    /// <summary>缺省驻留瓦片上限（逐项 LRU；只防极端半径把内存撑爆）。</summary>
    public const int DefaultMaxResidentTiles = 32768;

    private sealed class Entry
    {
        public float[] Cells = null!;
        public LinkedListNode<long> Node = null!;
    }

    private readonly Func<int, int, float> _source;
    private readonly int _cell;
    private readonly int _maxResidentTiles;
    private readonly Dictionary<long, Entry> _tiles = new();
    private readonly LinkedList<long> _order = new();

    /// <summary>
    /// <paramref name="source"/> 是列高函数的唯一注入点（x,z → cm）；格值首次访问时求值并缓存。
    /// </summary>
    public HeightFieldMatrix(
        Func<int, int, float> source,
        int cellSizeCm = DefaultCellSizeCm,
        int maxResidentTiles = DefaultMaxResidentTiles)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        if (cellSizeCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellSizeCm), "格边长必须为正");
        if (maxResidentTiles <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResidentTiles), "瓦片容量必须为正");
        _cell = cellSizeCm;
        _maxResidentTiles = maxResidentTiles;
    }

    /// <summary>格边长（cm）。</summary>
    public int CellSizeCm => _cell;

    public long Hits { get; private set; }
    public long Misses { get; private set; }
    public long Evictions { get; private set; }
    public int ResidentTiles => _tiles.Count;

    /// <summary>格索引：<c>floor(x / cell)</c>（负数向下取整，与 HLSL <c>floor</c> 同判据）。</summary>
    public int CellIndexOf(int x) => (int)MathF.Floor(x / (float)_cell);

    /// <summary>格左边界世界坐标（cm）。</summary>
    public int CellWorldOf(int cellIndex) => cellIndex * _cell;

    /// <summary>格内分数坐标 <c>u ∈ [0,1]</c>（唯一夹取实现）。</summary>
    public float FractionOf(int x) => Math.Clamp((x - CellIndexOf(x) * _cell) / (float)_cell, 0f, 1f);

    /// <summary>单格高度（懒求值并缓存）。</summary>
    public float CellHeight(int cellX, int cellZ)
    {
        int tx = FloorDiv(cellX, TileCells);
        int tz = FloorDiv(cellZ, TileCells);
        long key = ChunkSpace.ChunkKey(tx, 0, tz);

        if (!_tiles.TryGetValue(key, out var entry))
        {
            if (_tiles.Count >= _maxResidentTiles)
                EvictOldest();

            entry = new Entry
            {
                Cells = new float[TileCells * TileCells],
                Node = _order.AddLast(key),
            };
            Array.Fill(entry.Cells, float.NaN);
            _tiles[key] = entry;
            Misses++;
        }
        else
        {
            Hits++;
            Touch(entry);
        }

        int lx = cellX - tx * TileCells;
        int lz = cellZ - tz * TileCells;
        int index = lz * TileCells + lx;
        float value = entry.Cells[index];
        if (float.IsNaN(value))
        {
            value = _source(cellX * _cell, cellZ * _cell);
            entry.Cells[index] = value;
        }

        return value;
    }

    /// <summary>
    /// 双线性采样（边界夹取 + 索引换算的唯一实现）。
    /// <para>与 GPU 侧 <c>SampleFromBlock</c> 逐运算同序：<c>a=h00+(h10-h00)u; b=h01+(h11-h01)u; r=a+(b-a)v</c>。</para>
    /// </summary>
    public float Sample(int x, int z)
    {
        int cx = CellIndexOf(x);
        int cz = CellIndexOf(z);
        float u = FractionOf(x);
        float v = FractionOf(z);
        return Bilinear(
            CellHeight(cx, cz), CellHeight(cx + 1, cz),
            CellHeight(cx, cz + 1), CellHeight(cx + 1, cz + 1), u, v);
    }

    /// <summary>双线性核（CPU/GPU 共用的唯一公式）。</summary>
    public static float Bilinear(float h00, float h10, float h01, float h11, float u, float v)
    {
        float a = h00 + (h10 - h00) * u;
        float b = h01 + (h11 - h01) * u;
        return a + (b - a) * v;
    }

    /// <summary>X 向中心差分梯度（cm/cm）。</summary>
    public float GradientX(int x, int z) => (Sample(x + 1, z) - Sample(x - 1, z)) * 0.5f;

    /// <summary>Z 向中心差分梯度（cm/cm）。</summary>
    public float GradientZ(int x, int z) => (Sample(x, z + 1) - Sample(x, z - 1)) * 0.5f;

    /// <summary>
    /// footprint 覆盖的格值极值（含插值支撑格：右/下各多取一格，保证双线性极值不漏）。
    /// <para>CPU 段集合与 GPU 探针回传值都以本函数为唯一口径。</para>
    /// </summary>
    public (bool HasValue, float Min, float Max) QueryGroundRange(int minX, int minZ, int maxX, int maxZ)
    {
        int x0 = Math.Min(minX, maxX), x1 = Math.Max(minX, maxX);
        int z0 = Math.Min(minZ, maxZ), z1 = Math.Max(minZ, maxZ);

        int c0 = CellIndexOf(x0);
        int c1 = CellIndexOf(x1) + 1;
        int r0 = CellIndexOf(z0);
        int r1 = CellIndexOf(z1) + 1;

        float min = float.PositiveInfinity;
        float max = float.NegativeInfinity;
        for (int r = r0; r <= r1; r++)
        for (int c = c0; c <= c1; c++)
        {
            float value = CellHeight(c, r);
            if (value < min) min = value;
            if (value > max) max = value;
        }

        return float.IsInfinity(min) ? (false, 0f, 0f) : (true, min, max);
    }

    /// <summary>
    /// 由格值极值构造高度段集合：地表壳 + 水面一层 + 余量，末尾按 [{clampMinY},{clampMaxY}] 夹取。
    /// <para>夹取顺序固定为「先并段、后夹」：CPU 直算与 GPU 回传值都走这一条路径。</para>
    /// </summary>
    public static HeightSpanSet SpanOf(
        float minGround, float maxGround, in HeightBandPolicy policy, int marginCm, int clampMinY, int clampMaxY)
    {
        int minY = (int)MathF.Floor(minGround) - policy.SoilDepthCm;
        int maxY = (int)MathF.Ceiling(maxGround) + policy.SurfaceExtraAboveCm;

        if (marginCm > 0)
        {
            minY -= marginCm;
            maxY += marginCm;
        }

        var set = HeightSpanSet.Of(minY, maxY);

        // 水面：水下列从 ground 到海平面全是水，唯一可见面是海平面那一层顶面。
        if (minGround < policy.SeaLevelCm)
            set.Add(policy.SeaLevelCm - marginCm, policy.SeaLevelCm + marginCm);

        return set.Clamp(clampMinY, clampMaxY);
    }

    /// <summary>footprint → 高度段集合（格极值 + 带宽策略 + 世界夹取）。</summary>
    public HeightSpanSet QuerySpanSet(
        int minX, int minZ, int maxX, int maxZ,
        in HeightBandPolicy policy, int clampMinY, int clampMaxY, int marginCm = 0)
    {
        var range = QueryGroundRange(minX, minZ, maxX, maxZ);
        return range.HasValue
            ? SpanOf(range.Min, range.Max, policy, marginCm, clampMinY, clampMaxY)
            : HeightSpanSet.Empty;
    }

    /// <summary>
    /// 取以 (<paramref name="cellX"/>,<paramref name="cellZ"/>) 为左上角的 <paramref name="cellsAcross"/>² 格值块。
    /// <para>GPU 侧上传单元：块内相对索引与 <see cref="SampleFromBlock"/>/<see cref="RangeFromBlock"/> 的换算是唯一实现。</para>
    /// </summary>
    public void FillCellBlock(int cellX, int cellZ, int cellsAcross, Span<float> dst)
    {
        if (cellsAcross <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellsAcross), "块边长必须为正");
        if (dst.Length < cellsAcross * cellsAcross)
            throw new ArgumentException($"目标缓冲不足：需要 {cellsAcross * cellsAcross}，实际 {dst.Length}", nameof(dst));

        for (int r = 0; r < cellsAcross; r++)
        for (int c = 0; c < cellsAcross; c++)
            dst[r * cellsAcross + c] = CellHeight(cellX + c, cellZ + r);
    }

    /// <summary>块内双线性采样：索引换算/夹取/插值与 <see cref="Sample"/> 逐式一致（GPU 侧照此实现）。</summary>
    public static float SampleFromBlock(
        ReadOnlySpan<float> block, int cellsAcross, int blockCellX, int blockCellZ, int x, int z, int cellSizeCm)
    {
        int cx = (int)MathF.Floor(x / (float)cellSizeCm);
        int cz = (int)MathF.Floor(z / (float)cellSizeCm);
        float u = Math.Clamp((x - cx * cellSizeCm) / (float)cellSizeCm, 0f, 1f);
        float v = Math.Clamp((z - cz * cellSizeCm) / (float)cellSizeCm, 0f, 1f);

        int col = Math.Clamp(cx - blockCellX, 0, cellsAcross - 1);
        int row = Math.Clamp(cz - blockCellZ, 0, cellsAcross - 1);
        int nextCol = Math.Min(col + 1, cellsAcross - 1);
        int nextRow = Math.Min(row + 1, cellsAcross - 1);

        return Bilinear(
            block[row * cellsAcross + col],
            block[row * cellsAcross + nextCol],
            block[nextRow * cellsAcross + col],
            block[nextRow * cellsAcross + nextCol], u, v);
    }

    /// <summary>块内 footprint 极值：与 <see cref="QueryGroundRange"/> 同样的「右/下多取一格 + 夹到块内」。</summary>
    public static (bool HasValue, float Min, float Max) RangeFromBlock(
        ReadOnlySpan<float> block, int cellsAcross, int blockCellX, int blockCellZ,
        int minX, int minZ, int maxX, int maxZ, int cellSizeCm)
    {
        int x0 = Math.Min(minX, maxX), x1 = Math.Max(minX, maxX);
        int z0 = Math.Min(minZ, maxZ), z1 = Math.Max(minZ, maxZ);

        int c0 = (int)MathF.Floor(x0 / (float)cellSizeCm) - blockCellX;
        int c1 = (int)MathF.Floor(x1 / (float)cellSizeCm) + 1 - blockCellX;
        int r0 = (int)MathF.Floor(z0 / (float)cellSizeCm) - blockCellZ;
        int r1 = (int)MathF.Floor(z1 / (float)cellSizeCm) + 1 - blockCellZ;

        c0 = Math.Clamp(c0, 0, cellsAcross - 1);
        c1 = Math.Clamp(c1, 0, cellsAcross - 1);
        r0 = Math.Clamp(r0, 0, cellsAcross - 1);
        r1 = Math.Clamp(r1, 0, cellsAcross - 1);

        float min = float.PositiveInfinity;
        float max = float.NegativeInfinity;
        for (int r = r0; r <= r1; r++)
        for (int c = c0; c <= c1; c++)
        {
            float value = block[r * cellsAcross + c];
            if (value < min) min = value;
            if (value > max) max = value;
        }

        return float.IsInfinity(min) ? (false, 0f, 0f) : (true, min, max);
    }

    /// <summary>只清瓦片，不重置诊断计数（调用方按前后差读计数）。</summary>
    public void Clear()
    {
        _tiles.Clear();
        _order.Clear();
    }

    public void ResetDiagnostics()
    {
        Hits = 0;
        Misses = 0;
        Evictions = 0;
    }

    private static int FloorDiv(int value, int divisor) => (int)MathF.Floor(value / (float)divisor);

    private void Touch(Entry entry)
    {
        _order.Remove(entry.Node);
        _order.AddLast(entry.Node);
    }

    private void EvictOldest()
    {
        var oldest = _order.First;
        if (oldest is null) return;

        _order.RemoveFirst();
        _tiles.Remove(oldest.Value);
        Evictions++;
    }
}
