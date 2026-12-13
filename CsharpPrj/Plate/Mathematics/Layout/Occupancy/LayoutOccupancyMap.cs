using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Spatial;

namespace MathematicalAlgorithms.Layout.Occupancy;

/// <summary>
/// 布局稀疏占用地图：按 chunk 保存 accepted 足印覆盖格，作为物理、破坏、渲染共用的只读查询入口。
/// <para>不物化全局稠密三维建筑数组；空 chunk 不建表，查询只走哈希分块与覆盖格集合。</para>
/// </summary>
public sealed class LayoutOccupancyMap
{
    private readonly int _chunkSize;
    private readonly Dictionary<ChunkCoord, ChunkBucket> _chunks = new();
    private readonly HashSet<long> _occupiedCells = new();

    /// <summary>按 chunk 格宽构造；<paramref name="chunkSize"/> 必须为正且与矩阵分块协议一致。</summary>
    public LayoutOccupancyMap(int chunkSize)
    {
        if (chunkSize <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSize), "chunk 格宽必须为正");
        ChunkSpace.ShiftOf(chunkSize);
        _chunkSize = chunkSize;
    }

    /// <summary>占用格总数（去重后）。</summary>
    public long OccupiedCellCount => _occupiedCells.Count;

    /// <summary>已写入的 chunk 数。</summary>
    public int ResidentChunkCount => _chunks.Count;

    /// <summary>写入一个 accepted 足印；重复格按同一站点去重，不覆盖其他站点记录。</summary>
    public void Add(LayoutPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (!placement.Accepted) return;
        var footprint = placement.Footprint;
        if (footprint is null) return;

        foreach (var cell in EnumerateFootprintCells(footprint))
        {
            var key = ChunkCoord.Of(cell.X, cell.Y, cell.Z, _chunkSize);
            if (!_chunks.TryGetValue(key, out var bucket))
            {
                bucket = new ChunkBucket();
                _chunks[key] = bucket;
            }

            long cellKey = CellKey(cell.X, cell.Y, cell.Z);
            if (_occupiedCells.Add(cellKey))
                bucket.Cells.Add(cell);
        }
    }

    /// <summary>查询某格是否被任一 accepted 足印占用。</summary>
    public bool IsOccupied(int x, int y, int z)
    {
        var key = ChunkCoord.Of(x, y, z, _chunkSize);
        if (!_chunks.TryGetValue(key, out var bucket)) return false;

        foreach (var cell in bucket.Cells)
            if (cell.X == x && cell.Y == y && cell.Z == z)
                return true;

        return false;
    }

    /// <summary>枚举某 chunk 内的占用格；不保证顺序，调用方不得修改返回集合。</summary>
    public IReadOnlyList<LayoutFootprintCell> CellsInChunk(in ChunkCoord chunk)
    {
        return _chunks.TryGetValue(chunk, out var bucket) ? bucket.Cells : Array.Empty<LayoutFootprintCell>();
    }

    /// <summary>枚举当前全部已占用 chunk 坐标。</summary>
    public IEnumerable<ChunkCoord> ResidentChunks()
    {
        foreach (var key in _chunks.Keys)
            yield return key;
    }

    /// <summary>把 accepted 布局结果批量灌入占用地图；空结果不产生空 chunk。</summary>
    public void AddAll(IReadOnlyList<LayoutPlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        foreach (var placement in placements) Add(placement);
    }

    private static IEnumerable<LayoutFootprintCell> EnumerateFootprintCells(LayoutFootprint footprint)
    {
        if (footprint.Cells.Count > 0)
            return footprint.Cells;

        return footprint.EnumerateCells(LayoutPart.Unknown);
    }

    private static long CellKey(int x, int y, int z) =>
        HashCode.Combine(x, y, z);

    private sealed class ChunkBucket
    {
        public List<LayoutFootprintCell> Cells { get; } = new();
    }
}
