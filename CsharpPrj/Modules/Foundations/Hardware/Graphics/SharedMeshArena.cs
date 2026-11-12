using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 共享几何页（<see cref="IMeshArena"/> 的通用实现）：一页 = 一段 <typeparamref name="TVertex"/> 顶点区
/// + 一段 <see cref="uint"/> 索引区；切片在页内首次适配分配，顶点与索引各占一段连续区间。
/// <para><b>索引重定位</b>：<see cref="Write"/> 把块内局部索引改写为页内绝对索引（+ <c>VertexOffset</c>），
/// 因此合并后的绘制用 <c>DrawIndexed(indexCount, startIndex)</c> 即可，基顶点恒为 0——不需要实例缓冲，
/// 也不需要修改着色器。</para>
/// <para><b>增长</b>：容量不足时按倍增扩容并整体搬迁；切片存的是页内偏移，搬迁后仍然有效。</para>
/// <para><b>脏标记</b>：<see cref="Revision"/> 在写入/释放/扩容时自增；宿主据此决定是否把整页回写 GPU
/// （<c>IRenderDevice</c> 只有整缓冲更新入口，页粒度即回写粒度）。</para>
/// </summary>
public sealed class SharedMeshArena<TVertex> : IMeshArena
    where TVertex : unmanaged
{
    private readonly struct Run
    {
        public Run(int start, int count)
        {
            Start = start;
            Count = count;
        }

        public int Start { get; }
        public int Count { get; }
    }

    private readonly List<Run> _vertexRuns = new();
    private readonly List<Run> _indexRuns = new();
    private TVertex[] _vertices;
    private uint[] _indices;
    private int _vertexHigh;
    private int _indexHigh;

    public SharedMeshArena(int initialVertices = 4096, int initialIndices = 8192)
    {
        if (initialVertices <= 0)
            throw new ArgumentOutOfRangeException(nameof(initialVertices), "初始顶点容量必须为正");
        if (initialIndices <= 0)
            throw new ArgumentOutOfRangeException(nameof(initialIndices), "初始索引容量必须为正");

        VertexStride = Unsafe.SizeOf<TVertex>();
        _vertices = new TVertex[initialVertices];
        _indices = new uint[initialIndices];
    }

    /// <summary>单个顶点的字节数（由 <typeparamref name="TVertex"/> 的冻结布局给出，不在调用点手写 48）。</summary>
    public int VertexStride { get; }

    /// <summary>顶点页的宿主内存（整页回写 GPU 的入参；长度 = 容量）。</summary>
    public TVertex[] VertexPage => _vertices;

    /// <summary>索引页的宿主内存（整页回写 GPU 的入参；长度 = 容量）。</summary>
    public uint[] IndexPage => _indices;

    public int VertexCapacity => _vertices.Length;

    public int IndexCapacity => _indices.Length;

    /// <summary>页内已分配的顶点元素数（= 高水位 - 空闲区，诊断用）。</summary>
    public int VertexAllocated => _vertexHigh - FreeCount(_vertexRuns);

    /// <summary>页内已分配的索引元素数（诊断用）。</summary>
    public int IndexAllocated => _indexHigh - FreeCount(_indexRuns);

    /// <summary>写入/释放/扩容的自增标记；宿主用它判定「本页需要回写 GPU」。</summary>
    public long Revision { get; private set; }

    public MeshSlice Alloc(int vertexCount, int indexCount)
    {
        if (vertexCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(vertexCount), "顶点数必须为正");
        if (indexCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(indexCount), "索引数必须为正");

        int vertexOffset = Take(_vertexRuns, vertexCount);
        if (vertexOffset < 0)
        {
            if (_vertexHigh + vertexCount > _vertices.Length)
                GrowVertices(_vertexHigh + vertexCount);
            vertexOffset = _vertexHigh;
            _vertexHigh += vertexCount;
        }

        int indexOffset = Take(_indexRuns, indexCount);
        if (indexOffset < 0)
        {
            if (_indexHigh + indexCount > _indices.Length)
                GrowIndices(_indexHigh + indexCount);
            indexOffset = _indexHigh;
            _indexHigh += indexCount;
        }

        return new MeshSlice(vertexOffset, vertexCount, indexOffset, indexCount);
    }

    public void Write(in MeshSlice slice, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices)
    {
        if (slice.IsEmpty)
            throw new ArgumentException("不能写入空切片", nameof(slice));
        if (slice.VertexOffset < 0 || slice.VertexOffset + slice.VertexCount > _vertices.Length)
            throw new ArgumentOutOfRangeException(nameof(slice), "顶点切片越界");
        if (slice.IndexOffset < 0 || slice.IndexOffset + slice.IndexCount > _indices.Length)
            throw new ArgumentOutOfRangeException(nameof(slice), "索引切片越界");

        int expectedBytes = slice.VertexCount * VertexStride;
        if (vertices.Length != expectedBytes)
            throw new ArgumentException(
                $"顶点载荷 {vertices.Length} B 与切片 {slice.VertexCount}×{VertexStride} B 不符", nameof(vertices));
        if (indices.Length != slice.IndexCount)
            throw new ArgumentException(
                $"索引载荷 {indices.Length} 与切片 {slice.IndexCount} 不符", nameof(indices));

        var vertexDestination = MemoryMarshal.Cast<TVertex, byte>(
            _vertices.AsSpan(slice.VertexOffset, slice.VertexCount));
        vertices.CopyTo(vertexDestination);

        // 块内索引是相对该块顶点的局部值；合并提交前必须改写成页内绝对索引。
        var indexDestination = _indices.AsSpan(slice.IndexOffset, slice.IndexCount);
        for (int i = 0; i < indices.Length; i++)
        {
            uint local = indices[i];
            if (local >= (uint)slice.VertexCount)
                throw new ArgumentOutOfRangeException(nameof(indices),
                    $"块内索引 {local} 越出切片顶点数 {slice.VertexCount}");
            indexDestination[i] = local + (uint)slice.VertexOffset;
        }

        Revision++;
    }

    public void Free(in MeshSlice slice)
    {
        if (slice.IsEmpty)
            return;

        Return(_vertexRuns, slice.VertexOffset, slice.VertexCount);
        Return(_indexRuns, slice.IndexOffset, slice.IndexCount);
        Revision++;
    }

    /// <summary>整页清空（几何全量重建时使用）；容量保留。</summary>
    public void Reset()
    {
        _vertexRuns.Clear();
        _indexRuns.Clear();
        _vertexHigh = 0;
        _indexHigh = 0;
        Revision++;
    }

    /// <summary>按首次适配从空闲表取连续区段；无合适空洞时返回 -1（由调用方追加到高水位）。</summary>
    private static int Take(List<Run> runs, int count)
    {
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.Count < count)
                continue;

            int offset = run.Start;
            if (run.Count == count)
                runs.RemoveAt(i);
            else
                runs[i] = new Run(run.Start + count, run.Count - count);
            return offset;
        }

        return -1;
    }

    /// <summary>归还区段并与相邻空闲区合并，避免反复进出后碎成不可用的小洞。</summary>
    private static void Return(List<Run> runs, int start, int count)
    {
        if (count <= 0)
            return;

        int insert = 0;
        while (insert < runs.Count && runs[insert].Start < start)
            insert++;

        // 左右相邻则合并（runs 按 Start 升序维持）。
        bool mergesLeft = insert > 0 && runs[insert - 1].Start + runs[insert - 1].Count == start;
        bool mergesRight = insert < runs.Count && start + count == runs[insert].Start;

        if (mergesLeft && mergesRight)
        {
            var left = runs[insert - 1];
            var right = runs[insert];
            runs[insert - 1] = new Run(left.Start, left.Count + count + right.Count);
            runs.RemoveAt(insert);
            return;
        }

        if (mergesLeft)
        {
            var left = runs[insert - 1];
            runs[insert - 1] = new Run(left.Start, left.Count + count);
            return;
        }

        if (mergesRight)
        {
            var right = runs[insert];
            runs[insert] = new Run(start, count + right.Count);
            return;
        }

        runs.Insert(insert, new Run(start, count));
    }

    private static int FreeCount(List<Run> runs)
    {
        int total = 0;
        foreach (var run in runs)
            total += run.Count;
        return total;
    }

    private void GrowVertices(int required)
    {
        int capacity = _vertices.Length;
        while (capacity < required)
            capacity *= 2;

        Array.Resize(ref _vertices, capacity);
        Revision++;
    }

    private void GrowIndices(int required)
    {
        int capacity = _indices.Length;
        while (capacity < required)
            capacity *= 2;

        Array.Resize(ref _indices, capacity);
        Revision++;
    }
}
