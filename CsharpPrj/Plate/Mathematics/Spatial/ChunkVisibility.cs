using System.Diagnostics;
using MathematicalAlgorithms.Culling;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 一次候选生成的二级拆分（只读观测，不参与任何判定）。
/// <para>四段对应 <see cref="ChunkVisibility.Plan"/> 里真正花时间的四块；<see cref="Other"/> 是它们
/// 没解释掉的部分（列内记账、循环控制等）——差额为正是信息，说明还有未归段的代码。</para>
/// <para><see cref="Marks"/> 是本次记录实际发出的 <see cref="Stopwatch.GetTimestamp"/> 次数，
/// 供调用方按实测单次成本折算二级计时自身开销（不假定它可忽略）。</para>
/// </summary>
public readonly record struct CandidatePhaseTiming(
    TimeSpan Height,
    TimeSpan Frustum,
    TimeSpan Refine,
    TimeSpan Collect,
    TimeSpan Total,
    int Columns,
    int Candidates,
    int GeometryTests,
    int GeometryPassed,
    int Marks,
    long HeightTileHits = 0,
    long HeightTileMisses = 0)
{
    /// <summary>四段没覆盖的耗时（列内候选记账、循环控制等）。</summary>
    public TimeSpan Other => Total - Height - Frustum - Refine - Collect;
}

/// <summary>
/// 分块可见性规划：候选域枚举 + 视锥剔除 + 距离上限 + 近→远排序 + 限额截断 + 保守渲染域。
/// <para>纯计算：输入只有眼点/视锥/分块参数（可选高度提示），输出 <see cref="ChunkStreamSnapshot"/>;
/// 不读取世界内容、不持有版本或脏块状态。</para>
/// <para>垂直候选域不再只枚举眼点所在区块的邻域：同时并入 <c>heightSpan</c> 给出的内容高度带，
/// 从结构上保证「脚下地表」进入候选集（1 cm 世界里眼点比地表高约 1.6 m ≈ 10 个 16 cm 区块）。</para>
/// <para>候选域<b>定义</b>保持与朝向、配额无关（水平窗 × 内容高度带）：计数与保守渲染域按「整列」
/// 解析求出，不依赖逐块枚举；逐块枚举只覆盖该列与视锥相交的那一段。列级求交按 6 个半空间的
/// 「最大支撑 ≥ D」解出 Y 上的单侧界（<see cref="TryColumnRange"/>，O(1)），区间外的块
/// 必然通不过 <see cref="Frustum.Intersects"/>，无需访问。</para>
/// <para>诊断集合按需采集（<c>captureDiagnostics</c>）：热路径只计数量，不分配候选/几何通过坐标表；
/// 只有取证路径显式要求时才物化集合。两边的计数来自同一次枚举，口径不漂移。</para>
/// </summary>
public static class ChunkVisibility
{
    /// <summary>水平 footprint → 可能非空气的高度范围（cm）。为 null 时退化为眼点邻域枚举。</summary>
    public delegate HeightSpan HeightSpanQuery(float minX, float minZ, float maxX, float maxZ);

    /// <param name="heightSpan">高度带查询；必须是纯函数（同输入同输出，不携带跨帧可变状态）。</param>
    /// <param name="captureDiagnostics">true ⇒ 填充候选/几何通过坐标表供取证；false ⇒ 只计数量（热路径）。</param>
    public static ChunkStreamSnapshot Plan(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanQuery? heightSpan = null, bool captureDiagnostics = true)
    {
        CandidatePhaseTiming ignored = default;
        return Plan(eye, frustum, options, chunkSize, heightSpan, captureDiagnostics, ref ignored);
    }

    /// <summary>
    /// 同 <see cref="Plan(in Vec3, in Frustum, in ChunkStreamOptions, int, HeightSpanQuery?, bool)"/>，
    /// 额外回填候选生成的四段耗时与计数；<b>只读观测，不改变任何判定与输出</b>。
    /// </summary>
    public static ChunkStreamSnapshot Plan(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanQuery? heightSpan, bool captureDiagnostics, ref CandidatePhaseTiming timing)
    {
        long planStart = Stopwatch.GetTimestamp();
        long heightTicks = 0, frustumTicks = 0, refineTicks = 0, collectTicks = 0;
        int marks = 0;
        int columns = 0, geometryTests = 0, geometryPassed = 0;

        int horizontal = Math.Max(0, options.HorizontalChunks);
        int vertical = Math.Max(1, options.VerticalChunks);
        var eyeChunk = ChunkCoord.Of(eye, chunkSize);

        int maxVisible = options.MaxVisibleChunks > 0 ? options.MaxVisibleChunks : int.MaxValue;
        int candidateCount = 0;
        var candidates = captureDiagnostics ? new List<ChunkCoord>() : null;
        var visible = new List<(ChunkCoord Coord, float Distance, Aabb Bounds, Vec3 Center, float Planar)>();
        Aabb streamBounds = default;
        bool hasBounds = false;

        // 配额一旦填满，只对「水平距离不比方块中心更远」的 footprint 做视锥测试：
        // footprint 的水平距离是块中心距离的下界，所以不会漏掉更近的块，同时省掉绝大多数平面测试。
        // 判据同一把尺子：左侧是列的 XZ 平面距离，farthestKept 也只由录取块的 XZ 平面距离取最大值
        // （不能用 frustum.DistanceTo —— 斜视时含垂直分量，会把「本应剪掉」的远块放进来）。
        bool quotaFilled = false;
        float farthestKept = float.PositiveInfinity;

        // 半空间与列无关：每次 Plan 只导出一次，列级求交复用（避免逐列 stackalloc + 拷贝）。
        Span<Frustum.HalfSpace> planes = stackalloc Frustum.HalfSpace[6];
        frustum.CopyHalfSpaces(planes);

        for (int cx = eyeChunk.X - horizontal; cx <= eyeChunk.X + horizontal; cx++)
        for (int cz = eyeChunk.Z - horizontal; cz <= eyeChunk.Z + horizontal; cz++)
        {
            columns++;

            int minX = ChunkSpace.ChunkOrigin(cx, chunkSize);
            int minZ = ChunkSpace.ChunkOrigin(cz, chunkSize);
            int maxX = minX + chunkSize - 1;
            int maxZ = minZ + chunkSize - 1;

            float planarDistance = MathF.Sqrt(
                (cx - eyeChunk.X) * (cx - eyeChunk.X) + (cz - eyeChunk.Z) * (cz - eyeChunk.Z)) * chunkSize;

            int cy0, cy1;
            if (heightSpan != null)
            {
                // 有内容高度带 ⇒ 只枚举可能非空气的分块（空列直接跳过）。
                // 不用眼点邻域兜底：眼点周围全是空气，按距离排序会挤掉脚下的地表（tris=0 的来源）。
                long heightStart = Stopwatch.GetTimestamp();
                var span = heightSpan(minX, minZ, maxX, maxZ);
                heightTicks += Stopwatch.GetTimestamp() - heightStart;
                marks += 2;
                if (span.IsEmpty)
                    continue;
                cy0 = ChunkSpace.ChunkIndex(span.MinY, chunkSize);
                cy1 = ChunkSpace.ChunkIndex(span.MaxY, chunkSize);
            }
            else
            {
                cy0 = eyeChunk.Y - vertical;
                cy1 = eyeChunk.Y + vertical;
            }

            // 一列内各块包围盒的并集就是该列包围盒：候选计数与保守渲染域按整列解析累加，
            // 与逐块 Union 逐字节一致，但不产生逐块访问。
            var columnBounds = new Aabb(
                minX, ChunkSpace.ChunkOrigin(cy0, chunkSize), minZ,
                maxX, ChunkSpace.ChunkOrigin(cy1, chunkSize) + chunkSize - 1, maxZ);
            candidateCount += cy1 - cy0 + 1;
            streamBounds = hasBounds ? Union(streamBounds, columnBounds) : columnBounds;
            hasBounds = true;

            // 候选集合是「候选域全集」：取证路径按定义物化整列，热路径不分配。
            if (candidates != null)
            {
                for (int cy = cy0; cy <= cy1; cy++)
                    candidates.Add(new ChunkCoord(cx, cy, cz));
            }

            // 保守渲染域已累积完，这里才按配额裁剪视锥测试；该条件在整列上恒定。
            if (quotaFilled && planarDistance > farthestKept)
                continue;

            // 整列与视锥不相交 ⇒ 列内所有块都不可能通过，直接跳过。
            // 这里做列级解析求交，不是对「细高列盒」做保守球测试：块判据说到底也是逐平面
            // 「最大支撑 ≥ D」，footprint 的 x/z 支撑是常数，沿 Y 只剩单侧界，O(1) 即可解出区间；
            // 而列盒在 Y 上跨上千厘米时，中心 + 半径会尾数抵消（实测余量只剩 1e-4 cm 时判反）。
            long frustumStart = Stopwatch.GetTimestamp();
            bool columnIntersects = TryColumnRange(
                planes, minX, maxX, minZ, maxZ, chunkSize, out int rangeBottom, out int rangeTop);
            frustumTicks += Stopwatch.GetTimestamp() - frustumStart;
            marks += 2;
            if (!columnIntersects)
                continue;

            // 区间只保证覆盖（两端各含一个区块余量），精确判定交给逐块 Intersects。
            int top = Math.Min(cy1, rangeTop);
            int bottom = Math.Max(cy0, rangeBottom);
            if (bottom > top)
                continue;

            long refineStart = Stopwatch.GetTimestamp();
            for (int cy = bottom; cy <= top; cy++)
            {
                geometryTests++;

                var coord = new ChunkCoord(cx, cy, cz);
                var chunkBounds = coord.Bounds(chunkSize);

                // 配额在列内填满时，同列后续块仍按原口径跳过（保证几何通过集逐帧一致）。
                if (quotaFilled && planarDistance > farthestKept)
                    continue;

                if (!frustum.Intersects(chunkBounds))
                    continue;
                geometryPassed++;

                var center = new Vec3(
                    (chunkBounds.MinX + chunkBounds.MaxX) * 0.5f,
                    (chunkBounds.MinY + chunkBounds.MaxY) * 0.5f,
                    (chunkBounds.MinZ + chunkBounds.MaxZ) * 0.5f);

                float distance = frustum.DistanceTo(center);
                if (distance > options.MaxDistance)
                    continue;

                visible.Add((coord, distance, chunkBounds, center, planarDistance));
                if (!quotaFilled && visible.Count >= maxVisible)
                {
                    quotaFilled = true;
                    farthestKept = 0f;
                    foreach (var kept in visible)
                        if (kept.Planar > farthestKept) farthestKept = kept.Planar;
                }
            }
            refineTicks += Stopwatch.GetTimestamp() - refineStart;
            marks += 2;
        }

        // 结果收集与写表：排序 + 几何通过集/可见集三张表（含各自的 List 增长）。
        long collectStart = Stopwatch.GetTimestamp();

        // 近→远：渲染与流式都按此顺序消费，保证先看到近处数据。
        visible.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        // 配额截断前的几何通过集：与可见集合同一次构造，配额排除量可直接用差集得出。
        // 热路径不物化坐标表，但仍给出与集合长度同源的计数。
        List<ChunkCoord>? admittedChunks = null;
        if (captureDiagnostics)
        {
            admittedChunks = new List<ChunkCoord>(visible.Count);
            foreach (var kept in visible)
                admittedChunks.Add(kept.Coord);
        }

        int admittedCount = visible.Count;

        int take = Math.Min(visible.Count, maxVisible);
        var visibleChunks = new List<ChunkCoord>(take);
        var visibleBounds = new List<Aabb>(take);
        var visibleCenters = new List<Vec3>(take);
        for (int i = 0; i < take; i++)
        {
            visibleChunks.Add(visible[i].Coord);
            visibleBounds.Add(visible[i].Bounds);
            visibleCenters.Add(visible[i].Center);
        }

        collectTicks += Stopwatch.GetTimestamp() - collectStart;
        marks += 2;

        // 保守渲染域 = 候选范围并集（不因朝向裁掉射线可能进入的 chunk）。
        var snapshot = new ChunkStreamSnapshot(
            visibleChunks, streamBounds, candidateCount, visibleBounds, visibleCenters, frustum,
            candidates, admittedChunks, admittedCount);

        // 二级拆分：只回填观测值，不影响上面的任何判定与输出。
        timing = new CandidatePhaseTiming(
            TraceTickToTimeSpan(heightTicks),
            TraceTickToTimeSpan(frustumTicks),
            TraceTickToTimeSpan(refineTicks),
            TraceTickToTimeSpan(collectTicks),
            Stopwatch.GetElapsedTime(planStart),
            columns, candidateCount, geometryTests, geometryPassed, marks);
        return snapshot;
    }

    /// <summary>把「两次 GetTimestamp 之差」换算成 TimeSpan（delta 语义，不是时间点）。</summary>
    private static TimeSpan TraceTickToTimeSpan(long deltaTicks) =>
        deltaTicks <= 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(0, deltaTicks);

    /// <summary>
    /// 一列内可能通过 <see cref="Frustum.Intersects"/> 的竖直块区间（含两端各一个区块余量）。
    /// <para>逐块判据是 6 个半空间的「最大支撑 ≥ D」；footprint 的 x/z 支撑与 Y 无关，
    /// 于是每个平面把 Y 约束成单侧界（n.y &gt; 0 给下界、n.y &lt; 0 给上界），求交即区间。</para>
    /// <para>用 double 累加支撑：列在 Y 上可跨上千厘米，「中心 + 半径」会在大坐标下尾数抵消。</para>
    /// <para>返回 false 表示整列没有任何块能通过；返回 true 时区间只保证覆盖、不保证精确。</para>
    /// </summary>
    private static bool TryColumnRange(
        Span<Frustum.HalfSpace> planes, int minX, int maxX, int minZ, int maxZ, int chunkSize,
        out int bottom, out int top)
    {
        // 统一以「块底 y」为变量：n.y > 0 时块顶才是真正的约束面，
        // 用块底给出的下界更严，但两端各放宽一个区块即可覆盖（块高差 S-1 < S）。
        double lo = double.NegativeInfinity;
        double hi = double.PositiveInfinity;
        foreach (ref readonly var plane in planes)
        {
            double nx = plane.Normal.X, ny = plane.Normal.Y, nz = plane.Normal.Z;
            // 与 Intersects 同口径：整数端点外扩半个体素。
            double support = Math.Max(nx * (minX - 0.5), nx * (maxX + 0.5))
                           + Math.Max(nz * (minZ - 0.5), nz * (maxZ + 0.5));
            double rhs = plane.D - support;

            if (Math.Abs(ny) < 1e-9)
            {
                if (rhs > 0)
                {
                    bottom = top = 0;
                    return false; // 与 Y 无关：整列在这一侧之外
                }
                continue;
            }

            if (ny > 0) lo = Math.Max(lo, rhs / ny - 0.5);
            else hi = Math.Min(hi, rhs / ny + 0.5);
        }

        bottom = BlockOf(lo - chunkSize, chunkSize);
        top = BlockOf(hi, chunkSize);
        return true;
    }

    /// <summary>世界 Y → 区块下标；先夹到可表示范围，±1e9 等价于「无界」。</summary>
    private static int BlockOf(double y, int chunkSize) =>
        ChunkSpace.ChunkIndex(ChunkSpace.ToVoxel((float)Math.Clamp(y, -1e9, 1e9)), chunkSize);

    private static Aabb Union(in Aabb a, in Aabb b) => new(
        Math.Min(a.MinX, b.MinX), Math.Min(a.MinY, b.MinY), Math.Min(a.MinZ, b.MinZ),
        Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxY, b.MaxY), Math.Max(a.MaxZ, b.MaxZ));
}
