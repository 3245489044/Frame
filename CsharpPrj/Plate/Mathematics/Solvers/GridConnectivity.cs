using MathematicalAlgorithms.Spatial;

namespace MathematicalAlgorithms.Solvers;

/// <summary>
/// 6 邻接连通算子（格坐标、确定性顺序）。内核不认识体素/方块语义，只认「可通行位图」。
/// <para>顺序契约：种子按给定顺序；BFS 邻接固定 −X,+X,−Y,+Y,−Z,+Z；
/// 连通标号按输入格集顺序取种子、邻接同上。同一输入 ⇒ 逐位相同结果。</para>
/// <para>全部缓冲由调用方提供并复用，本算子不分配数组。</para>
/// </summary>
public static class GridConnectivity
{
    /// <summary>
    /// 多源 6 邻接可达集。<paramref name="seeds"/> 允许与 <paramref name="queue"/> 前段别名。
    /// 返回 BFS 实际出队格数（= 可达格数）。
    /// </summary>
    public static int Reach6(
        in VoxelGridShape shape,
        ReadOnlySpan<byte> passable,
        ReadOnlySpan<int> seeds,
        Span<byte> reached,
        Span<int> queue)
        => Reach6Core(shape, passable, default, false, seeds, reached, queue);

    /// <summary>整数位图重载：0 = 不通，非 0 = 可通行（调用方可用既有 int 缓冲做临时位图）。</summary>
    public static int Reach6(
        in VoxelGridShape shape,
        ReadOnlySpan<int> passable,
        ReadOnlySpan<int> seeds,
        Span<byte> reached,
        Span<int> queue)
        => Reach6Core(shape, default, passable, true, seeds, reached, queue);

    private static int Reach6Core(
        in VoxelGridShape shape,
        ReadOnlySpan<byte> bytePassable,
        ReadOnlySpan<int> intPassable,
        bool intMask,
        ReadOnlySpan<int> seeds,
        Span<byte> reached,
        Span<int> queue)
    {
        var space = shape;
        int cells = Volume(space, intMask ? intPassable.Length : bytePassable.Length,
            intMask ? nameof(intPassable) : nameof(bytePassable));
        if (cells == 0) return 0;
        RequireShapeBuffer(reached.Length, cells, nameof(reached));
        RequireShapeBuffer(queue.Length, cells, nameof(queue));

        reached.Slice(0, cells).Clear();

        int sizeX = space.SizeX;
        int sizeY = space.SizeY;
        int sizeZ = space.SizeZ;
        int layerStride = sizeX * sizeY;

        int tail = 0;
        for (int k = 0; k < seeds.Length; k++)
        {
            int index = seeds[k];
            if ((uint)index >= (uint)cells)
                throw new ArgumentOutOfRangeException(nameof(seeds), index, $"种子索引越界（合法 0..{cells - 1}）");
            if (!IsPassable(index, intMask, bytePassable, intPassable) || reached[index] != 0) continue;
            reached[index] = 1;
            queue[tail++] = index;
        }

        int head = 0;
        int visited = 0;
        while (head < tail)
        {
            int index = queue[head++];
            visited++;

            int ix = index % sizeX;
            int rest = (index - ix) / sizeX;
            int iy = rest % sizeY;
            int iz = (rest - iy) / sizeY;

            if (ix > 0) Push6(index - 1, intMask, bytePassable, intPassable, reached, queue, ref tail);
            if (ix + 1 < sizeX) Push6(index + 1, intMask, bytePassable, intPassable, reached, queue, ref tail);
            if (iy > 0) Push6(index - sizeX, intMask, bytePassable, intPassable, reached, queue, ref tail);
            if (iy + 1 < sizeY) Push6(index + sizeX, intMask, bytePassable, intPassable, reached, queue, ref tail);
            if (iz > 0) Push6(index - layerStride, intMask, bytePassable, intPassable, reached, queue, ref tail);
            if (iz + 1 < sizeZ) Push6(index + layerStride, intMask, bytePassable, intPassable, reached, queue, ref tail);
        }

        return visited;
    }

    /// <summary>
    /// 只在 <paramref name="cells"/> 给定格集上起种子，沿 <paramref name="mask"/> 的 6 邻接标号；
    /// 未列出的 mask 格可被动染上标签，但不单独起新分量（与旧「断裂格列表 + 位图扩散」口径一致）。
    /// 返回分量数；<paramref name="labels"/> 其余位置写 −1。
    /// </summary>
    public static int LabelComponents6(
        in VoxelGridShape shape,
        ReadOnlySpan<byte> mask,
        ReadOnlySpan<int> cells,
        Span<int> labels,
        Span<int> queue)
    {
        var space = shape;
        int volume = Volume(space, mask.Length, nameof(mask));
        if (volume == 0) return 0;
        RequireShapeBuffer(labels.Length, volume, nameof(labels));
        RequireShapeBuffer(queue.Length, volume, nameof(queue));

        labels.Slice(0, volume).Fill(-1);

        int sizeX = space.SizeX;
        int sizeY = space.SizeY;
        int sizeZ = space.SizeZ;
        int layerStride = sizeX * sizeY;
        int components = 0;

        for (int k = 0; k < cells.Length; k++)
        {
            int start = cells[k];
            if ((uint)start >= (uint)volume)
                throw new ArgumentOutOfRangeException(nameof(cells), start, $"格索引越界（合法 0..{volume - 1}）");
            if (mask[start] == 0 || labels[start] >= 0) continue;

            int head = 0;
            int tail = 0;
            labels[start] = components;
            queue[tail++] = start;

            while (head < tail)
            {
                int index = queue[head++];
                int ix = index % sizeX;
                int rest = (index - ix) / sizeX;
                int iy = rest % sizeY;
                int iz = (rest - iy) / sizeY;

                if (ix > 0) Visit6(index - 1, mask, labels, queue, components, ref tail);
                if (ix + 1 < sizeX) Visit6(index + 1, mask, labels, queue, components, ref tail);
                if (iy > 0) Visit6(index - sizeX, mask, labels, queue, components, ref tail);
                if (iy + 1 < sizeY) Visit6(index + sizeX, mask, labels, queue, components, ref tail);
                if (iz > 0) Visit6(index - layerStride, mask, labels, queue, components, ref tail);
                if (iz + 1 < sizeZ) Visit6(index + layerStride, mask, labels, queue, components, ref tail);
            }

            components++;
        }

        return components;
    }

    /// <summary>
    /// 稀疏版连通标号：只把 <paramref name="cells"/> 上的标签重置为 −1，不做整卷 <c>Fill(-1)</c>。
    /// <para>前提：<paramref name="mask"/> 只在 <paramref name="cells"/> 上为 1（调用方维护的精确位图），
    /// 因此 BFS 只会访问这些格，标签重置范围与之等价。</para>
    /// </summary>
    public static int LabelComponents6Cells(
        in VoxelGridShape shape,
        ReadOnlySpan<byte> mask,
        ReadOnlySpan<int> cells,
        Span<int> labels,
        Span<int> queue)
    {
        var space = shape;
        int volume = Volume(space, mask.Length, nameof(mask));
        if (volume == 0) return 0;
        RequireShapeBuffer(labels.Length, volume, nameof(labels));
        RequireShapeBuffer(queue.Length, volume, nameof(queue));

        // 只重置本格集：其余位置不参与本次标号，也不再被读取。
        for (int k = 0; k < cells.Length; k++)
        {
            int index = cells[k];
            if ((uint)index >= (uint)volume)
                throw new ArgumentOutOfRangeException(nameof(cells), index, $"格索引越界（合法 0..{volume - 1}）");
            labels[index] = -1;
        }

        int sizeX = space.SizeX;
        int sizeY = space.SizeY;
        int sizeZ = space.SizeZ;
        int layerStride = sizeX * sizeY;
        int components = 0;

        for (int k = 0; k < cells.Length; k++)
        {
            int start = cells[k];
            if (mask[start] == 0 || labels[start] >= 0) continue;

            int head = 0;
            int tail = 0;
            labels[start] = components;
            queue[tail++] = start;

            while (head < tail)
            {
                int index = queue[head++];
                int ix = index % sizeX;
                int rest = (index - ix) / sizeX;
                int iy = rest % sizeY;
                int iz = (rest - iy) / sizeY;

                if (ix > 0) Visit6(index - 1, mask, labels, queue, components, ref tail);
                if (ix + 1 < sizeX) Visit6(index + 1, mask, labels, queue, components, ref tail);
                if (iy > 0) Visit6(index - sizeX, mask, labels, queue, components, ref tail);
                if (iy + 1 < sizeY) Visit6(index + sizeX, mask, labels, queue, components, ref tail);
                if (iz > 0) Visit6(index - layerStride, mask, labels, queue, components, ref tail);
                if (iz + 1 < sizeZ) Visit6(index + layerStride, mask, labels, queue, components, ref tail);
            }

            components++;
        }

        return components;
    }

    private static bool IsPassable(
        int index,
        bool intMask,
        ReadOnlySpan<byte> bytePassable,
        ReadOnlySpan<int> intPassable) =>
        intMask ? intPassable[index] != 0 : bytePassable[index] != 0;

    private static void Push6(
        int candidate,
        bool intMask,
        ReadOnlySpan<byte> bytePassable,
        ReadOnlySpan<int> intPassable,
        Span<byte> reached,
        Span<int> queue,
        ref int tail)
    {
        if (reached[candidate] != 0 || !IsPassable(candidate, intMask, bytePassable, intPassable)) return;
        reached[candidate] = 1;
        queue[tail++] = candidate;
    }

    private static void Visit6(
        int candidate,
        ReadOnlySpan<byte> mask,
        Span<int> labels,
        Span<int> queue,
        int component,
        ref int tail)
    {
        if (mask[candidate] == 0 || labels[candidate] >= 0) return;
        labels[candidate] = component;
        queue[tail++] = candidate;
    }

    private static int Volume(in VoxelGridShape shape, int length, string paramName)
    {
        if (!shape.IsValid) return 0;

        long volume = shape.Volume;
        if (volume > int.MaxValue)
            throw new NotSupportedException($"网格体素 {volume} 超出单数组上限，本算子不做分块");
        if (length < volume)
            throw new ArgumentException($"缓冲长度 {length} 小于网格总格数 {volume}", paramName);
        return (int)volume;
    }

    private static void RequireShapeBuffer(int length, int cells, string paramName)
    {
        if (length < cells)
            throw new ArgumentException($"缓冲长度 {length} 小于网格总格数 {cells}", paramName);
    }
}
