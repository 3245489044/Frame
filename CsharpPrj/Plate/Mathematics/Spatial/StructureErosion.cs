namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 三轴占用网格只读视图（格坐标；越界一律视为非实体）。
/// <para>实现方负责真值来源；本接口不承诺缓存，调用方（如 <see cref="StructureErosion"/>）自行做一次快照。</para>
/// </summary>
public interface IOccupancyGrid3D
{
    int MinX { get; }
    int MinY { get; }
    int MinZ { get; }
    int SizeX { get; }
    int SizeY { get; }
    int SizeZ { get; }
    bool IsSolid(int x, int y, int z);
}

/// <summary>网格线性索引口径：<c>(x-MinX) + SizeX * ((y-MinY) + SizeY * (z-MinZ))</c>，与 TS 侧逐位一致。</summary>
public static class OccupancyIndex
{
    public static long Volume(IOccupancyGrid3D grid) => (long)grid.SizeX * grid.SizeY * grid.SizeZ;

    public static int Of(IOccupancyGrid3D grid, int x, int y, int z) =>
        (x - grid.MinX) + grid.SizeX * ((y - grid.MinY) + grid.SizeY * (z - grid.MinZ));

    public static void Decode(IOccupancyGrid3D grid, int index, out int x, out int y, out int z)
    {
        int ix = index % grid.SizeX;
        int rest = (index - ix) / grid.SizeX;
        int iy = rest % grid.SizeY;
        int iz = (rest - iy) / grid.SizeY;
        x = grid.MinX + ix;
        y = grid.MinY + iy;
        z = grid.MinZ + iz;
    }
}

/// <summary>结构塌落策略：全部数值由声明面注入，内核不含任何字面量阈值。</summary>
/// <param name="SectionRadius">同层截面窗口半径；窗口格数 = (2r+1)²。</param>
/// <param name="SectionMin">截面达到该值即视为「厚格」，不参与薄片判定。</param>
/// <param name="ThinMaxHeight">薄柱允许的最大连续高度（格）。</param>
/// <param name="Rounds">最大剥离轮数；0 = 只做地面可达塌落，关闭侵蚀。</param>
/// <param name="Margin">求值盒相对命中格包围盒的外扩容差（格）。</param>
public readonly record struct StructurePolicy(
    int SectionRadius,
    int SectionMin,
    int ThinMaxHeight,
    int Rounds,
    int Margin);

/// <summary>塌落增量：索引升序、格坐标包围盒（含端点）；空结果包围盒全 0。</summary>
public readonly record struct StructureErosionResult(
    int Count,
    int[] Indices,
    int MinX,
    int MinY,
    int MinZ,
    int MaxX,
    int MaxY,
    int MaxZ,
    int Rounds);

/// <summary>
/// 结构塌落内核：地面可达集 + 薄片柱高侵蚀，确定性、有界。
/// <para>算法：有效实体集 S → 从 MinY 层做 6 邻接 BFS 得 grounded → S 中不可达者塌落；
/// 随后每轮在求值盒内找「薄格且连续薄柱高 &gt; 上限」的格并移除，再重做一次 BFS。</para>
/// <para>与文档 §3.2 的差异（有意）：候选不再要求「正下方无实体」。该附加条件会使 thinHeight 恒等于 1，
/// 使「薄柱超限」判据永不成立；改为直接以薄柱高度判定，1 格厚 × 10 高薄片可由顶部逐轮剥到上限高度。</para>
/// </summary>
public static class StructureErosion
{
    public static StructureErosionResult Erode(
        IOccupancyGrid3D grid,
        in StructurePolicy policy,
        ReadOnlySpan<int> seeds)
    {
        ArgumentNullException.ThrowIfNull(grid);
        Validate(policy);

        // in 参数不能被局部函数捕获：先复制成局部量（结构体 5 个 int，零分配）。
        var limits = policy;

        int sizeX = grid.SizeX;
        int sizeY = grid.SizeY;
        int sizeZ = grid.SizeZ;
        long volume = OccupancyIndex.Volume(grid);
        if (volume <= 0)
            throw new ArgumentOutOfRangeException(nameof(grid), "网格各轴必须为正");
        if (volume > int.MaxValue)
            throw new NotSupportedException($"网格体素 {volume} 超出单数组上限，本内核不做分块");

        int cellCount = (int)volume;
        var solid = new bool[cellCount];
        var removed = new bool[cellCount];
        var reached = new bool[cellCount];
        var queue = new int[cellCount];

        for (int iz = 0; iz < sizeZ; iz++)
        for (int iy = 0; iy < sizeY; iy++)
        {
            int rowBase = sizeX * (iy + sizeY * iz);
            int worldY = grid.MinY + iy;
            for (int ix = 0; ix < sizeX; ix++)
                solid[rowBase + ix] = grid.IsSolid(grid.MinX + ix, worldY, grid.MinZ + iz);
        }

        bool IsEffective(int index) => solid[index] && !removed[index];

        void CollapseUngrounded()
        {
            Array.Clear(reached);
            int head = 0;
            int tail = 0;
            int layerStride = sizeX * sizeY;

            // 起点枚举：底层 z→x 升序（确定性来源之一）。
            for (int iz = 0; iz < sizeZ; iz++)
            for (int ix = 0; ix < sizeX; ix++)
            {
                int index = ix + layerStride * iz;
                if (!IsEffective(index) || reached[index]) continue;
                reached[index] = true;
                queue[tail++] = index;
            }

            while (head < tail)
            {
                int index = queue[head++];
                int ix = index % sizeX;
                int rest = (index - ix) / sizeX;
                int iy = rest % sizeY;
                int iz = (rest - iy) / sizeY;

                // 邻接顺序固定 X→Y→Z。
                if (ix > 0) Push(index - 1);
                if (ix + 1 < sizeX) Push(index + 1);
                if (iy > 0) Push(index - sizeX);
                if (iy + 1 < sizeY) Push(index + sizeX);
                if (iz > 0) Push(index - layerStride);
                if (iz + 1 < sizeZ) Push(index + layerStride);
            }

            for (int index = 0; index < cellCount; index++)
            {
                if (!IsEffective(index) || reached[index]) continue;
                removed[index] = true;
            }

            void Push(int index)
            {
                if (reached[index] || !IsEffective(index)) return;
                reached[index] = true;
                queue[tail++] = index;
            }
        }

        var region = BuildRegion(grid, seeds, limits.Margin);

        CollapseUngrounded();

        int rounds = 0;
        if (limits.Rounds > 0 && !region.IsEmpty)
        {
            var prevThin = new int[sizeX * sizeZ];
            var currThin = new int[sizeX * sizeZ];
            var unstable = new List<int>();

            for (int round = 0; round < limits.Rounds; round++)
            {
                unstable.Clear();
                Array.Clear(prevThin);

                // 自下而上单趟：thinHeight(c) = 薄格 ? 1 + thinHeight(下方) : 0（下方可在求值盒外）。
                for (int iy = 0; iy < sizeY; iy++)
                {
                    Array.Clear(currThin);
                    for (int iz = 0; iz < sizeZ; iz++)
                    {
                        int rowBase = sizeX * (iy + sizeY * iz);
                        int flatBase = iz * sizeX;
                        for (int ix = 0; ix < sizeX; ix++)
                        {
                            int index = rowBase + ix;
                            if (!IsEffective(index)) continue;

                            int section = CountSection(ix, iy, iz);
                            if (section >= limits.SectionMin) continue;

                            int thinHeight = 1 + prevThin[flatBase + ix];
                            currThin[flatBase + ix] = thinHeight;
                            if (thinHeight <= limits.ThinMaxHeight) continue;

                            if (!region.Contains(grid.MinX + ix, grid.MinY + iy, grid.MinZ + iz)) continue;
                            unstable.Add(index);
                        }
                    }

                    (prevThin, currThin) = (currThin, prevThin);
                }

                if (unstable.Count == 0) break;

                foreach (int index in unstable) removed[index] = true;
                rounds++;
                CollapseUngrounded();
            }
        }

        return Collect(removed, grid, rounds);

        int CountSection(int ix, int iy, int iz)
        {
            int minX = Math.Max(0, ix - limits.SectionRadius);
            int maxX = Math.Min(sizeX - 1, ix + limits.SectionRadius);
            int minZ = Math.Max(0, iz - limits.SectionRadius);
            int maxZ = Math.Min(sizeZ - 1, iz + limits.SectionRadius);
            int total = 0;
            for (int z = minZ; z <= maxZ; z++)
            {
                int rowBase = sizeX * (iy + sizeY * z);
                for (int x = minX; x <= maxX; x++)
                {
                    int index = rowBase + x;
                    if (solid[index] && !removed[index]) total++;
                }
            }

            return total;
        }
    }

    private static StructureErosionResult Collect(bool[] removed, IOccupancyGrid3D grid, int rounds)
    {
        int count = 0;
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;

        var indices = new List<int>();
        for (int index = 0; index < removed.Length; index++)
        {
            if (!removed[index]) continue;
            indices.Add(index);
            count++;

            int ix = index % grid.SizeX;
            int rest = (index - ix) / grid.SizeX;
            int iy = rest % grid.SizeY;
            int iz = (rest - iy) / grid.SizeY;

            int x = grid.MinX + ix;
            int y = grid.MinY + iy;
            int z = grid.MinZ + iz;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (z < minZ) minZ = z;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
            if (z > maxZ) maxZ = z;
        }

        if (count == 0)
            return new StructureErosionResult(0, Array.Empty<int>(), 0, 0, 0, 0, 0, 0, rounds);

        return new StructureErosionResult(count, indices.ToArray(), minX, minY, minZ, maxX, maxY, maxZ, rounds);
    }

    private static Region BuildRegion(IOccupancyGrid3D grid, ReadOnlySpan<int> seeds, int margin)
    {
        if (seeds.Length == 0) return Region.Empty;

        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        long volume = OccupancyIndex.Volume(grid);

        foreach (int index in seeds)
        {
            if (index < 0 || index >= volume)
                throw new ArgumentOutOfRangeException(nameof(seeds), index, $"种子索引越界（合法 0..{volume - 1}）");

            OccupancyIndex.Decode(grid, index, out int x, out int y, out int z);
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (z < minZ) minZ = z;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
            if (z > maxZ) maxZ = z;
        }

        var expanded = new Region(minX - margin, minY - margin, minZ - margin, maxX + margin, maxY + margin, maxZ + margin);
        return expanded.Intersect(
            grid.MinX, grid.MinY, grid.MinZ,
            grid.MinX + grid.SizeX - 1, grid.MinY + grid.SizeY - 1, grid.MinZ + grid.SizeZ - 1);
    }

    private static void Validate(in StructurePolicy policy)
    {
        if (policy.SectionRadius < 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.SectionRadius, "截面半径不能为负");
        if (policy.SectionMin < 1)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.SectionMin, "截面下限必须 ≥ 1");
        if (policy.ThinMaxHeight < 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.ThinMaxHeight, "薄柱上限不能为负");
        if (policy.Rounds < 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.Rounds, "轮数不能为负");
        if (policy.Margin < 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.Margin, "外扩容差不能为负");
    }

    /// <summary>整数格区域（含端点）；<see cref="Region.Empty"/> 以 Max &lt; Min 表示。</summary>
    private readonly record struct Region(int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ)
    {
        public static Region Empty => new(0, 0, 0, -1, -1, -1);

        public bool IsEmpty => MaxX < MinX || MaxY < MinY || MaxZ < MinZ;

        public bool Contains(int x, int y, int z) =>
            x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && z >= MinZ && z <= MaxZ;

        public Region Intersect(int minX, int minY, int minZ, int maxX, int maxY, int maxZ) => new(
            Math.Max(MinX, minX), Math.Max(MinY, minY), Math.Max(MinZ, minZ),
            Math.Min(MaxX, maxX), Math.Min(MaxY, maxY), Math.Min(MaxZ, maxZ));
    }
}
