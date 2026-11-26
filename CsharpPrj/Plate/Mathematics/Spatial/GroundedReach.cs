namespace MathematicalAlgorithms.Spatial;

/// <summary>可达集策略：<paramref name="BaseY"/> 为 BFS 起点层（世界格坐标，通常为地基层 MinY）。</summary>
public readonly record struct ReachPolicy(int BaseY);

/// <summary>可达集结果：<paramref name="Unreachable"/> 为实体但不可达的格索引（升序）。</summary>
public readonly record struct ReachResult(int ReachableCount, int[] Unreachable);

/// <summary>
/// 地面可达集内核：从指定层实体出发的 6 邻接 BFS，回答「哪些实体格仍与地面连通」。
/// <para>确定性：起点枚举 z→x 升序、FIFO 队列、邻接顺序固定 X→Y→Z、无随机无时间。</para>
/// </summary>
public static class GroundedReach
{
    public static ReachResult Flood(IOccupancyGrid3D grid, in ReachPolicy policy, Span<byte> visited)
    {
        ArgumentNullException.ThrowIfNull(grid);

        long volume = OccupancyIndex.Volume(grid);
        if (volume <= 0)
            throw new ArgumentOutOfRangeException(nameof(grid), "网格各轴必须为正");
        if (volume > int.MaxValue)
            throw new NotSupportedException($"网格体素 {volume} 超出单数组上限");

        int cellCount = (int)volume;
        if (visited.Length != cellCount)
            throw new ArgumentException($"掩码长度必须等于网格体素 {cellCount}，收到 {visited.Length}", nameof(visited));

        int maxY = grid.MinY + grid.SizeY - 1;
        if (policy.BaseY < grid.MinY || policy.BaseY > maxY)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.BaseY, $"起点层必须落在 [{grid.MinY}, {maxY}]");

        visited.Clear();

        int sizeX = grid.SizeX;
        int sizeY = grid.SizeY;
        int sizeZ = grid.SizeZ;
        int layerStride = sizeX * sizeY;
        int baseLayer = (policy.BaseY - grid.MinY) * sizeX;

        var queue = new int[cellCount];
        int head = 0;
        int tail = 0;

        for (int iz = 0; iz < sizeZ; iz++)
        for (int ix = 0; ix < sizeX; ix++)
        {
            int index = baseLayer + ix + layerStride * iz;
            if (visited[index] != 0 || !grid.IsSolid(grid.MinX + ix, policy.BaseY, grid.MinZ + iz)) continue;
            visited[index] = 1;
            queue[tail++] = index;
        }

        int reachable = tail;

        while (head < tail)
        {
            int index = queue[head++];
            int ix = index % sizeX;
            int rest = (index - ix) / sizeX;
            int iy = rest % sizeY;
            int iz = (rest - iy) / sizeY;
            int worldY = grid.MinY + iy;
            int worldZ = grid.MinZ + iz;

            if (ix > 0) Push(visited, index - 1, grid.MinX + ix - 1, worldY, worldZ);
            if (ix + 1 < sizeX) Push(visited, index + 1, grid.MinX + ix + 1, worldY, worldZ);
            if (iy > 0) Push(visited, index - sizeX, grid.MinX + ix, worldY - 1, worldZ);
            if (iy + 1 < sizeY) Push(visited, index + sizeX, grid.MinX + ix, worldY + 1, worldZ);
            if (iz > 0) Push(visited, index - layerStride, grid.MinX + ix, worldY, worldZ - 1);
            if (iz + 1 < sizeZ) Push(visited, index + layerStride, grid.MinX + ix, worldY, worldZ + 1);
        }

        var unreachable = new List<int>();
        for (int iz = 0; iz < sizeZ; iz++)
        for (int iy = 0; iy < sizeY; iy++)
        {
            int rowBase = sizeX * (iy + sizeY * iz);
            int worldY = grid.MinY + iy;
            for (int ix = 0; ix < sizeX; ix++)
            {
                int index = rowBase + ix;
                if (visited[index] != 0) continue;
                if (!grid.IsSolid(grid.MinX + ix, worldY, grid.MinZ + iz)) continue;
                unreachable.Add(index);
            }
        }

        return new ReachResult(reachable, unreachable.ToArray());

        // ref struct 不能被局部函数捕获：掩码按参数传入。
        void Push(Span<byte> mask, int index, int x, int y, int z)
        {
            if (mask[index] != 0) return;
            if (!grid.IsSolid(x, y, z)) return;
            mask[index] = 1;
            queue[tail++] = index;
            reachable++;
        }
    }
}
