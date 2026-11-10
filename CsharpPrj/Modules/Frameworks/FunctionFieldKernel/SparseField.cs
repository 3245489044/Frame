using System;
using System.Collections.Generic;

namespace FunctionFieldKernel;

/// <summary>
/// 函数化场内核：<b>存"怎么算"（基底函数） + 只存写过的格（稀疏覆盖）</b>，按坐标求值。
/// <para>定位：与体素语义解耦的二维/三维整数场。值类型 <typeparamref name="T"/> 由调用方决定
/// （颜色、ID、标志位等），内核不认识 air/节点/材质/厘米。</para>
/// <para>读取优先级：<b>稀疏覆盖 &gt; 基底函数</b>。没写过的格不占内存，只按"写过的分块"建表；
/// 块内用 <c>Dictionary&lt;int,T&gt;</c>，因此 2D 用途（固定 z）不会为未使用的 Y 层分配任何元素。</para>
/// <para>线程模型：<b>非线程安全</b>，写入只在单线程（主线程）。后台读者只能读
/// <see cref="DrainDirty"/> 之外已经稳定的分块，不得跨线程共写。</para>
/// </summary>
public sealed class SparseField<T>
{
    private readonly IFieldFunction<T>? _function;
    private readonly int _chunkSize;
    private readonly int _shift;

    private readonly Dictionary<long, Dictionary<int, T>> _chunks = new();
    private readonly Dictionary<long, FieldChunkCoord> _coords = new();

    /// <summary>分块最后写入版本；只增不减（消费方依赖"首次写入版本"判断是否需重采样）。</summary>
    private readonly Dictionary<long, long> _chunkVersions = new();

    private readonly HashSet<long> _dirtyKeys = new();
    private readonly List<FieldDirtyChunk> _dirty = new();

    private long _version;

    /// <param name="function">基底函数；<c>null</c> ⇒ 未写入处返回 <c>default</c>。</param>
    /// <param name="chunkSize">分块边长（2 的幂，默认 32）。</param>
    public SparseField(IFieldFunction<T>? function = null, int chunkSize = FieldChunkMath.DefaultChunkSize)
    {
        _shift = FieldChunkMath.ShiftOf(chunkSize);
        _chunkSize = chunkSize;
        _function = function;
    }

    public int ChunkSize => _chunkSize;

    /// <summary>场版本：任一有效变更（写入/删除/裁剪/清空）自增，供整场缓存判失效。</summary>
    public long Version => _version;

    /// <summary>基底函数参数签名；无函数时为 0。</summary>
    public long BaseSignature => _function?.Signature ?? 0L;

    public bool HasFunction => _function is not null;

    /// <summary>已建立的分块数（只有写过的块）。</summary>
    public int ChunkCount => _chunks.Count;

    /// <summary>覆盖格总数（不含基底函数隐含的格）。</summary>
    public int CellCount { get; private set; }

    public int PendingDirtyCount => _dirty.Count;

    // ── 求值 ─────────────────────────────────────────────────────

    /// <summary>按整数格坐标求值：覆盖优先，否则问基底函数。</summary>
    public T Evaluate(int x, int y, int z)
    {
        long key = FieldChunkMath.Key(
            FieldChunkMath.ChunkIndex(x, _chunkSize),
            FieldChunkMath.ChunkIndex(y, _chunkSize),
            FieldChunkMath.ChunkIndex(z, _chunkSize));

        if (_chunks.TryGetValue(key, out var table) &&
            table.TryGetValue(LocalIndex3(x, y, z), out var value))
        {
            return value;
        }

        return EvaluateBase(x, y, z);
    }

    /// <summary>
    /// 按连续坐标最近邻求值（各轴 <c>Floor</c>，负坐标不向零截断，与体素侧 <c>WorldUnits.CellOf</c> 同口径）。
    /// <para>取最近邻而非双线性：值域是调用方定义的离散量（ID/标志/调色板槽位），插值会造出
    /// 声明面里不存在的值；且最近邻与既有逐像素路径逐格等价，接入时不改变输出。</para>
    /// </summary>
    public T EvaluateNearest(float x, float y, float z)
        => Evaluate((int)MathF.Floor(x), (int)MathF.Floor(y), (int)MathF.Floor(z));

    /// <summary>
    /// 按归一化 UV 求值（二维用途）：<c>u,v ∈ [0,1]</c> 线性映射到 <c>[0,width) × [0,height)</c> 的整数格，
    /// 再按 floor 口径取格。
    /// </summary>
    /// <param name="z">所在层（二维用例固定 0，三维用例为实际层号）。</param>
    public T EvaluateUv(float u, float v, int z, int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "宽度必须为正");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "高度必须为正");

        int x = Math.Clamp((int)MathF.Floor(Math.Clamp(u, 0f, 1f) * width), 0, width - 1);
        int y = Math.Clamp((int)MathF.Floor(Math.Clamp(v, 0f, 1f) * height), 0, height - 1);
        return Evaluate(x, y, z);
    }

    /// <summary>只查稀疏覆盖，不触发基底函数。</summary>
    public bool TryGetOverride(int x, int y, int z, out T value)
    {
        long key = FieldChunkMath.Key(
            FieldChunkMath.ChunkIndex(x, _chunkSize),
            FieldChunkMath.ChunkIndex(y, _chunkSize),
            FieldChunkMath.ChunkIndex(z, _chunkSize));

        if (_chunks.TryGetValue(key, out var table) &&
            table.TryGetValue(LocalIndex3(x, y, z), out value!))
        {
            return true;
        }

        value = default!;
        return false;
    }

    // ── 写入（唯一写入口） ────────────────────────────────────────

    /// <summary>写单格；值未变化时不产生版本变更。</summary>
    public void Write(int x, int y, int z, T value)
    {
        if (!SetCell(x, y, z, value, out long key, out var coord)) return;
        CellCount++;
        Commit(++_version, key, coord);
    }

    /// <summary>把矩形/立方体区域整块写成同一个值（稀疏：只建区域覆盖到的分块）。</summary>
    public void Write(in FieldBlock block, T value)
    {
        bool changed = false;
        var touched = new Dictionary<long, FieldChunkCoord>();

        for (int z = block.MinZ; z <= block.MaxZ; z++)
        for (int y = block.MinY; y <= block.MaxY; y++)
        for (int x = block.MinX; x <= block.MaxX; x++)
        {
            if (!SetCell(x, y, z, value, out long key, out var coord)) continue;
            changed = true;
            CellCount++;
            touched[key] = coord;
        }

        if (changed) Commit(++_version, touched);
    }

    /// <summary>按区域逐格求值写入（值由 <paramref name="valueOf"/> 给出，例如局部渐变/纹理规则）。</summary>
    public void Write(in FieldBlock block, Func<int, int, int, T> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);

        bool changed = false;
        var touched = new Dictionary<long, FieldChunkCoord>();

        for (int z = block.MinZ; z <= block.MaxZ; z++)
        for (int y = block.MinY; y <= block.MaxY; y++)
        for (int x = block.MinX; x <= block.MaxX; x++)
        {
            if (!SetCell(x, y, z, valueOf(x, y, z), out long key, out var coord)) continue;
            changed = true;
            CellCount++;
            touched[key] = coord;
        }

        if (changed) Commit(++_version, touched);
    }

    /// <summary>删除单格覆盖（恢复基底函数取值）；原本就没有覆盖 ⇒ 返回 false 且不动版本。</summary>
    public bool RemoveOverride(int x, int y, int z)
    {
        int cx = FieldChunkMath.ChunkIndex(x, _chunkSize);
        int cy = FieldChunkMath.ChunkIndex(y, _chunkSize);
        int cz = FieldChunkMath.ChunkIndex(z, _chunkSize);
        long key = FieldChunkMath.Key(cx, cy, cz);

        if (!_chunks.TryGetValue(key, out var table) || !table.Remove(LocalIndex3(x, y, z)))
            return false;

        CellCount--;
        if (table.Count == 0)
        {
            _chunks.Remove(key);
            _coords.Remove(key);
        }

        Commit(++_version, key, new FieldChunkCoord(cx, cy, cz));
        return true;
    }

    // ── 版本 / 脏区 ─────────────────────────────────────────────

    /// <summary>分块最后一次写入的版本；从未写过返回 0。</summary>
    public long VersionOf(in FieldChunkCoord chunk)
        => _chunkVersions.TryGetValue(chunk.Key, out long version) ? version : 0L;

    /// <summary>
    /// 分块内容签名 = 基底函数签名 ⊕ 分块写版本。上层拿它做缓存键：
    /// 基底参数变化 ⇒ 全部分块失效；单块写入 ⇒ 只有该块签名变化。
    /// </summary>
    public long SignatureOf(in FieldChunkCoord chunk)
        => unchecked(BaseSignature * 1099511628211L ^ VersionOf(chunk));

    /// <summary>取走脏块快照并清空（版本表保留）。</summary>
    public IReadOnlyList<FieldDirtyChunk> DrainDirty()
    {
        if (_dirty.Count == 0) return Array.Empty<FieldDirtyChunk>();

        var drained = _dirty.ToArray();
        _dirty.Clear();
        _dirtyKeys.Clear();
        return drained;
    }

    // ── 释放 / 裁剪 ─────────────────────────────────────────────

    /// <summary>丢弃一个分块的覆盖，返回释放的格数（丢弃即恢复基底取值，故自增版本并标脏）。</summary>
    public int DropChunk(in FieldChunkCoord chunk)
    {
        long key = chunk.Key;
        if (!_chunks.TryGetValue(key, out var table)) return 0;

        int removed = table.Count;
        _chunks.Remove(key);
        _coords.Remove(key);
        CellCount -= removed;
        Commit(++_version, key, chunk);
        return removed;
    }

    /// <summary>
    /// 裁剪：只保留与 <paramref name="keep"/> 相交的分块，返回释放的格数。
    /// <para>用于 UI 背景这类"视野外块不再需要"的场景。</para>
    /// </summary>
    public int Trim(in FieldBlock keep)
    {
        List<FieldChunkCoord>? dropped = null;
        foreach (var pair in _coords)
        {
            if (!keep.IntersectsChunk(pair.Value, _chunkSize))
                (dropped ??= new List<FieldChunkCoord>()).Add(pair.Value);
        }

        if (dropped is null) return 0;

        long version = ++_version;
        int cells = 0;
        foreach (var chunk in dropped)
        {
            long key = chunk.Key;
            if (_chunks.TryGetValue(key, out var table))
            {
                cells += table.Count;
                CellCount -= table.Count;
            }

            _chunks.Remove(key);
            _coords.Remove(key);
            MarkDirty(key, chunk, version);
        }

        return cells;
    }

    /// <summary>清空全部覆盖（基底函数重新生效）；空场不产生版本变更。</summary>
    public void Clear()
    {
        if (_chunks.Count == 0) return;

        var coords = new List<FieldChunkCoord>(_coords.Values);
        _chunks.Clear();
        _coords.Clear();
        CellCount = 0;

        long version = ++_version;
        foreach (var chunk in coords)
            MarkDirty(chunk.Key, chunk, version);
    }

    // ── 内部 ─────────────────────────────────────────────────────

    private T EvaluateBase(int x, int y, int z) => _function is null ? default! : _function.Evaluate(x, y, z);

    /// <summary>写格但不改版本；返回是否真的改变了内容。</summary>
    private bool SetCell(int x, int y, int z, T value, out long key, out FieldChunkCoord coord)
    {
        int cx = FieldChunkMath.ChunkIndex(x, _chunkSize);
        int cy = FieldChunkMath.ChunkIndex(y, _chunkSize);
        int cz = FieldChunkMath.ChunkIndex(z, _chunkSize);
        FieldChunkMath.ValidateChunkIndex(cx, cy, cz);

        key = FieldChunkMath.Key(cx, cy, cz);
        coord = new FieldChunkCoord(cx, cy, cz);
        int local = LocalIndex3(x, y, z);

        if (_chunks.TryGetValue(key, out var table))
        {
            if (table.TryGetValue(local, out var existing) &&
                EqualityComparer<T>.Default.Equals(existing, value))
            {
                return false;
            }

            table[local] = value;
            return true;
        }

        table = new Dictionary<int, T>(16) { [local] = value };
        _chunks[key] = table;
        _coords[key] = coord;
        return true;
    }

    private void Commit(long version, long key, FieldChunkCoord coord)
        => MarkDirty(key, coord, version);

    private void Commit(long version, Dictionary<long, FieldChunkCoord> touched)
    {
        foreach (var pair in touched)
            MarkDirty(pair.Key, pair.Value, version);
    }

    private void MarkDirty(long key, FieldChunkCoord coord, long version)
    {
        _chunkVersions[key] = version;
        if (_dirtyKeys.Add(key))
            _dirty.Add(new FieldDirtyChunk(coord, version));
    }

    private int LocalIndex3(int x, int y, int z) =>
        FieldChunkMath.LocalIndex(x, _chunkSize) |
        (FieldChunkMath.LocalIndex(y, _chunkSize) << _shift) |
        (FieldChunkMath.LocalIndex(z, _chunkSize) << (2 * _shift));
}
