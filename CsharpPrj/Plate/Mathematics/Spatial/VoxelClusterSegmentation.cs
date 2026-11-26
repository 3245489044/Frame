using MathematicalAlgorithms.Stochastic;

namespace MathematicalAlgorithms.Spatial;

/// <summary>体素网格形状：格坐标原点 + 各轴格数；索引口径与 <see cref="OccupancyIndex"/> 一致。</summary>
public readonly record struct VoxelGridShape(int MinX, int MinY, int MinZ, int SizeX, int SizeY, int SizeZ)
{
    public bool IsValid => SizeX > 0 && SizeY > 0 && SizeZ > 0;

    public long Volume => (long)SizeX * SizeY * SizeZ;

    public int Index(int x, int y, int z) =>
        (x - MinX) + SizeX * ((y - MinY) + SizeY * (z - MinZ));

    public void Decode(int index, out int x, out int y, out int z)
    {
        int ix = index % SizeX;
        int rest = (index - ix) / SizeX;
        int iy = rest % SizeY;
        int iz = (rest - iy) / SizeY;
        x = MinX + ix;
        y = MinY + iy;
        z = MinZ + iz;
    }
}

/// <summary>簇切分策略：格数、跨度、材质分界三约束；盐值只影响前沿裁决顺序。</summary>
public readonly record struct SegmentPolicy(
    int Connectivity,
    int MaxCells,
    int MaxExtentCm,
    int CellSizeCm,
    uint Salt,
    int MaterialSplit);

/// <summary>簇切分结果：<see cref="Offsets"/> 长度 = 簇数 + 1，<see cref="Cells"/>/<see cref="Materials"/> 等长。</summary>
public readonly record struct ClusterResult(int Count, int[] Offsets, int[] Cells, int[] Materials);

/// <summary>
/// 连通簇切分内核：把格集切成若干连通簇，并集恒等于输入（t=0 与洞口互补）、无重复。
/// <para>确定性：输入去重升序、前沿按 <see cref="RandomHash"/> 混合键取最小、邻接顺序固定 X→Y→Z。</para>
/// <para><see cref="SegmentPolicy.MaterialSplit"/> 非 0 时同簇不跨材质；不同材质格留在剩余集里另起簇。</para>
/// </summary>
public static class VoxelClusterSegmentation
{
    public static ClusterResult Segment(
        ReadOnlySpan<int> cells,
        in VoxelGridShape shape,
        in SegmentPolicy policy,
        Func<int, int> materialOf)
    {
        ArgumentNullException.ThrowIfNull(materialOf);
        Validate(shape, policy);

        // in 参数不能被局部函数捕获：复制成本地量（两个小结构体）。
        var space = shape;
        var limits = policy;

        long volume = space.Volume;
        var order = new int[cells.Length];
        int distinct = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            int index = cells[i];
            if (index < 0 || index >= volume)
                throw new ArgumentOutOfRangeException(nameof(cells), index, $"格索引越界（合法 0..{volume - 1}）");
            order[distinct++] = index;
        }

        Array.Sort(order, 0, distinct);
        if (distinct > 1)
        {
            int unique = 1;
            for (int i = 1; i < distinct; i++)
            {
                if (order[i] != order[unique - 1]) order[unique++] = order[i];
            }

            distinct = unique;
        }

        Array.Resize(ref order, distinct);

        var remaining = new HashSet<int>(order);
        var materials = new Dictionary<int, int>(distinct);
        var clusterCells = new List<int>(distinct);
        var clusterMaterials = new List<int>(distinct);
        var offsets = new List<int> { 0 };
        var frontier = new List<int>();
        var frontierSet = new HashSet<int>();

        for (int s = 0; s < distinct; s++)
        {
            int start = order[s];
            if (!remaining.Remove(start)) continue;

            int material = Material(start);
            var cluster = new List<int> { start };
            space.Decode(start, out int startX, out int startY, out int startZ);
            int minX = startX, maxX = startX;
            int minY = startY, maxY = startY;
            int minZ = startZ, maxZ = startZ;

            frontier.Clear();
            frontierSet.Clear();
            PushNeighbors(start, startX, startY, startZ);

            while (cluster.Count < limits.MaxCells)
            {
                int bestPos = -1;
                uint bestKey = uint.MaxValue;
                for (int i = 0; i < frontier.Count; i++)
                {
                    int index = frontier[i];
                    space.Decode(index, out int x, out int y, out int z);
                    if (!FitsInExtent(x, y, z)) continue;
                    if (limits.MaterialSplit != 0 && Material(index) != material) continue;

                    uint key = RandomHash.Mix((uint)(index ^ (int)limits.Salt));
                    if (key >= bestKey) continue;
                    bestKey = key;
                    bestPos = i;
                }

                if (bestPos < 0) break;

                int chosen = frontier[bestPos];
                frontier.RemoveAt(bestPos);
                frontierSet.Remove(chosen);
                if (!remaining.Remove(chosen)) continue;

                cluster.Add(chosen);
                space.Decode(chosen, out int cx, out int cy, out int cz);
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cy < minY) minY = cy;
                if (cy > maxY) maxY = cy;
                if (cz < minZ) minZ = cz;
                if (cz > maxZ) maxZ = cz;
                PushNeighbors(chosen, cx, cy, cz);
            }

            cluster.Sort();
            foreach (int index in cluster)
            {
                clusterCells.Add(index);
                clusterMaterials.Add(Material(index));
            }

            offsets.Add(clusterCells.Count);
            continue;

            bool FitsInExtent(int x, int y, int z)
            {
                long extentX = (long)(Math.Max(maxX, x) - Math.Min(minX, x) + 1) * limits.CellSizeCm;
                long extentY = (long)(Math.Max(maxY, y) - Math.Min(minY, y) + 1) * limits.CellSizeCm;
                long extentZ = (long)(Math.Max(maxZ, z) - Math.Min(minZ, z) + 1) * limits.CellSizeCm;
                return extentX <= limits.MaxExtentCm && extentY <= limits.MaxExtentCm && extentZ <= limits.MaxExtentCm;
            }

            void PushNeighbors(int index, int x, int y, int z)
            {
                if (x > space.MinX) Push(index - 1);
                if (x < space.MinX + space.SizeX - 1) Push(index + 1);
                if (y > space.MinY) Push(index - space.SizeX);
                if (y < space.MinY + space.SizeY - 1) Push(index + space.SizeX);
                if (z > space.MinZ) Push(index - space.SizeX * space.SizeY);
                if (z < space.MinZ + space.SizeZ - 1) Push(index + space.SizeX * space.SizeY);

                void Push(int candidate)
                {
                    if (!remaining.Contains(candidate)) return;
                    if (!frontierSet.Add(candidate)) return;
                    frontier.Add(candidate);
                }
            }
        }

        int Material(int index)
        {
            if (materials.TryGetValue(index, out int cached)) return cached;
            int value = materialOf(index);
            materials[index] = value;
            return value;
        }

        return new ClusterResult(offsets.Count - 1, offsets.ToArray(), clusterCells.ToArray(), clusterMaterials.ToArray());
    }

    private static void Validate(in VoxelGridShape shape, in SegmentPolicy policy)
    {
        if (!shape.IsValid)
            throw new ArgumentOutOfRangeException(nameof(shape), $"网格各轴必须为正，收到 ({shape.SizeX},{shape.SizeY},{shape.SizeZ})");
        if (policy.Connectivity != 6)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.Connectivity, "当前只定义 6 邻接");
        if (policy.MaxCells < 1)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.MaxCells, "单簇格数上限必须 ≥ 1");
        if (policy.MaxExtentCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.MaxExtentCm, "单簇跨度上限必须为正");
        if (policy.CellSizeCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.CellSizeCm, "格边长必须为正");
    }
}
