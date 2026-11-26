namespace MathematicalAlgorithms.Spatial;

/// <summary>整数格包围盒（格坐标）：含端点区间 = [Min, Min + Size - 1]。</summary>
public readonly record struct GridBounds(int MinX, int MinY, int MinZ, int SizeX, int SizeY, int SizeZ)
{
    public int MaxX => MinX + SizeX - 1;
    public int MaxY => MinY + SizeY - 1;
    public int MaxZ => MinZ + SizeZ - 1;

    public bool IsValid => SizeX > 0 && SizeY > 0 && SizeZ > 0;

    public bool Contains(int x, int y, int z) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && z >= MinZ && z <= MaxZ;

    public void Validate(string paramName)
    {
        if (!IsValid)
            throw new ArgumentOutOfRangeException(paramName, $"GridBounds 各轴格数必须为正，收到 ({SizeX},{SizeY},{SizeZ})");
    }
}

/// <summary>
/// 支撑探针：返回该列自 <paramref name="fromYCm"/> 向下 <paramref name="depthCm"/> 内的最高实体顶面（cm）；无支撑返回 null。
/// <para>连续坐标入口由 <see cref="VirtualGrid.AsProbe"/> 提供，落地内核只依赖本委托。</para>
/// </summary>
public delegate int? SupportProbe(double xCm, double zCm, double fromYCm, int depthCm);

/// <summary>
/// 函数式稀疏占用网格：只读真值 + 按查询惰性求值 + 有界 LRU，不物化全矩阵。
/// <para>与 <see cref="ChunkOccupancy"/> 的区别：后者是「分块载荷派生的位掩码摘要」，本类是任意真值源上的通用惰性视图，
/// 两者不互为第二真值。列键打包复用 <see cref="ChunkSpace.ColumnKey"/>，本类不另写位宽。</para>
/// <para>诊断语义：<see cref="Degraded"/> = 因容量上限被挤出而需要重新向真值求值的查询数（结果不变，仅变慢）；
/// <see cref="OutOfBounds"/> = 落在声明界外的查询数（列在界外或整段扫描在界下）。界上方的查询按空气处理，不计数。</para>
/// </summary>
public sealed class VirtualGrid
{
    private readonly record struct QueryKey(int X, int Z, int FromY, int DepthCm);

    private sealed class CacheEntry
    {
        public QueryKey Key;
        public int? Top;
        public LinkedListNode<CacheEntry>? Node;
    }

    private readonly Func<int, int, int, bool> _solidAt;
    private readonly GridBounds _bounds;
    private readonly int _cellSizeCm;
    private readonly int _maxResidentQueries;
    private readonly Dictionary<QueryKey, CacheEntry> _cache = new();
    private readonly LinkedList<CacheEntry> _order = new();

    public VirtualGrid(
        Func<int, int, int, bool> solidAt,
        in GridBounds bounds,
        int cellSizeCm = 1,
        int maxResidentQueries = 4096)
    {
        _solidAt = solidAt ?? throw new ArgumentNullException(nameof(solidAt));
        bounds.Validate(nameof(bounds));
        if (cellSizeCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellSizeCm), cellSizeCm, "格边长必须为正");
        if (maxResidentQueries < 0)
            throw new ArgumentOutOfRangeException(nameof(maxResidentQueries), maxResidentQueries, "记忆上限不能为负");

        _bounds = bounds;
        _cellSizeCm = cellSizeCm;
        _maxResidentQueries = maxResidentQueries;
    }

    public GridBounds Bounds => _bounds;

    public int CellSizeCm => _cellSizeCm;

    /// <summary>命中缓存的查询数。</summary>
    public long Hits { get; private set; }

    /// <summary>未命中缓存的查询数（含被插入与被挤出的）。</summary>
    public long Misses { get; private set; }

    /// <summary>因容量上限被挤出后重新向真值求值的查询数；&gt; 0 表示记忆耗尽但仍正确。</summary>
    public long Degraded { get; private set; }

    /// <summary>落在声明界外的查询数。</summary>
    public long OutOfBounds { get; private set; }

    public int ResidentQueries => _cache.Count;

    /// <summary>点查询：界外返回 null（并计入 <see cref="OutOfBounds"/>）。</summary>
    public bool? IsSolid(int x, int y, int z)
    {
        if (!_bounds.Contains(x, y, z))
        {
            OutOfBounds++;
            return null;
        }

        return _solidAt(x, y, z);
    }

    /// <summary>
    /// 列扫描：自 <paramref name="fromY"/> 格起（含该格）向下 <paramref name="depthCells"/> 格，
    /// 返回最高实体格的顶面（cm）；无实体返回 null。
    /// </summary>
    public int? ColumnTop(int x, int z, int fromY, int depthCells)
    {
        if (depthCells <= 0)
            throw new ArgumentOutOfRangeException(nameof(depthCells), depthCells, "扫描深度必须为正");

        if (x < _bounds.MinX || x > _bounds.MaxX || z < _bounds.MinZ || z > _bounds.MaxZ)
        {
            OutOfBounds++;
            return null;
        }

        if (fromY < _bounds.MinY)
        {
            OutOfBounds++;
            return null;
        }

        int startY = Math.Min(fromY, _bounds.MaxY);
        int stopY = Math.Max(fromY - depthCells + 1, _bounds.MinY);

        var key = new QueryKey(x, z, fromY, depthCells);
        if (_cache.TryGetValue(key, out var hit))
        {
            Hits++;
            Touch(hit);
            return hit.Top;
        }

        Misses++;
        int? top = Scan(x, z, startY, stopY);
        Store(key, top);
        return top;
    }

    /// <summary>连续坐标适配：把 cm 坐标折算为格坐标后走 <see cref="ColumnTop"/>。</summary>
    public SupportProbe AsProbe()
    {
        int cell = _cellSizeCm;
        return (xCm, zCm, fromYCm, depthCm) =>
        {
            if (!double.IsFinite(xCm) || !double.IsFinite(zCm) || !double.IsFinite(fromYCm))
                throw new ArgumentOutOfRangeException(nameof(xCm), $"探针坐标必须是有限数：({xCm},{fromYCm},{zCm})");
            if (depthCm <= 0)
                throw new ArgumentOutOfRangeException(nameof(depthCm), depthCm, "探针扫描深度必须为正");

            int ix = (int)Math.Floor(xCm / cell);
            int iz = (int)Math.Floor(zCm / cell);
            int iy = (int)Math.Floor(fromYCm / cell);
            int depthCells = Math.Max(1, (int)Math.Ceiling(depthCm / (double)cell));
            return ColumnTop(ix, iz, iy, depthCells);
        };
    }

    /// <summary>内容版本变化（换种子 / 新增弹坑）时清空记忆；诊断计数按运行累计，不重置。</summary>
    public void Clear()
    {
        _cache.Clear();
        _order.Clear();
    }

    private int? Scan(int x, int z, int startY, int stopY)
    {
        for (int y = startY; y >= stopY; y--)
        {
            if (_solidAt(x, y, z))
                return (y + 1) * _cellSizeCm;
        }

        return null;
    }

    private void Store(QueryKey key, int? top)
    {
        if (_maxResidentQueries == 0)
        {
            Degraded++;
            return;
        }

        var entry = new CacheEntry { Key = key, Top = top };
        entry.Node = _order.AddFirst(entry);
        _cache[key] = entry;

        if (_cache.Count <= _maxResidentQueries)
            return;

        // 超限：挤掉最久未访问者；被挤出的查询下次需重新求值，计入 Degraded。
        var oldest = _order.Last!;
        _order.RemoveLast();
        _cache.Remove(oldest.Value.Key);
        Degraded++;
    }

    private void Touch(CacheEntry entry)
    {
        if (entry.Node is null || entry.Node.List is null)
            return;

        _order.Remove(entry.Node);
        entry.Node = _order.AddFirst(entry);
    }
}

/// <summary>
/// 体素列键（XZ 打包）：唯一实现委托给 <see cref="ChunkSpace.ColumnKey"/>，本类只负责范围校验。
/// <para>21 位/轴 + offset 1&lt;&lt;20 ⇒ 有符号范围 ±1,048,575；超出即显式抛错，不静默碰撞（H15）。</para>
/// </summary>
public static class VoxelColumns
{
    /// <summary>单轴可表示的最大绝对值（含）。</summary>
    public const int AxisLimit = (1 << 20) - 1;

    /// <summary>列键；越界抛 <see cref="ArgumentOutOfRangeException"/>（不掩码截断）。</summary>
    public static long Key(int x, int z)
    {
        if (x < -AxisLimit || x > AxisLimit)
            throw new ArgumentOutOfRangeException(nameof(x), x, $"列坐标超出 ±{AxisLimit}");
        if (z < -AxisLimit || z > AxisLimit)
            throw new ArgumentOutOfRangeException(nameof(z), z, $"列坐标超出 ±{AxisLimit}");

        return ChunkSpace.ColumnKey(x, z);
    }

    /// <summary>非抛出版本：越界返回 false。</summary>
    public static bool TryKey(int x, int z, out long key)
    {
        if (x < -AxisLimit || x > AxisLimit || z < -AxisLimit || z > AxisLimit)
        {
            key = 0;
            return false;
        }

        key = ChunkSpace.ColumnKey(x, z);
        return true;
    }
}
