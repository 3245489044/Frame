using System.Diagnostics;
using MathematicalAlgorithms.Culling;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Spatial;

/// <summary>规划门控的可数判据（只读）：<see cref="Plans"/> 真正重算次数，<see cref="Reuses"/> 复用上拍结果次数。</summary>
public readonly record struct PlanGateStats(long Plans, long Reuses, long ForcedPlans)
{
    /// <summary>门控判定总次数（Plans + Reuses）。</summary>
    public long Evaluations => Plans + Reuses;
}

/// <summary>
/// 「输入值未变 ⇒ 复用上一拍规划结果」的通用门控（值类型键，判定零分配）。
/// <para>键由调用方定义为 readonly record struct（逐字段相等）；本类型只持有「上一拍键 + 三个计数」，
/// 不解释键的业务含义。复用方必须保证「键相等 ⇒ 输出等价」——Plan 是纯函数，输入即全部依赖。</para>
/// <para><see cref="ForceNext"/> 让下一次必定重算（取证时对齐稳态帧）；<see cref="Stats"/> 供可数判据。</para>
/// </summary>
public sealed class PlanGate<TKey> where TKey : struct, IEquatable<TKey>
{
    private TKey _last;
    private bool _hasLast;
    private bool _forced;
    private long _plans;
    private long _reuses;
    private long _forcedPlans;

    /// <summary>true ⇒ 本拍必须重算（键变化或被强制）；false ⇒ 上拍结果仍然有效。</summary>
    public bool ShouldReplan(in TKey key)
    {
        if (_forced)
        {
            _forced = false;
            _forcedPlans++;
            _plans++;
            _last = key;
            _hasLast = true;
            return true;
        }

        if (_hasLast && _last.Equals(key))
        {
            _reuses++;
            return false;
        }

        _plans++;
        _last = key;
        _hasLast = true;
        return true;
    }

    /// <summary>下一次一定重算（不计入「键变化」，另记 <see cref="PlanGateStats.ForcedPlans"/>）。</summary>
    public void ForceNext() => _forced = true;

    public PlanGateStats Stats => new(_plans, _reuses, _forcedPlans);

    public void Reset()
    {
        _last = default;
        _hasLast = false;
        _forced = false;
        _plans = 0;
        _reuses = 0;
        _forcedPlans = 0;
    }
}

/// <summary>
/// <see cref="ChunkVisibility.PlanCore"/> 的全部门控输入：相机 pose/视锥参数、分块与配额参数、世界版本、脏块。
/// <para>键相等 ⇒ 候选/可见性输出逐项相同（Plan 不读任何其它可变状态）。世界编辑必须体现在
/// <see cref="WorldVersion"/>（或 <see cref="Dirty"/>）上，否则门控会复用旧结果。</para>
/// </summary>
public readonly record struct ChunkPlanKey(
    float EyeX, float EyeY, float EyeZ,
    float Yaw, float Pitch, float Fov, float Aspect,
    int ChunkSize, int HorizontalChunks, int VerticalChunks, int MaxVisibleChunks,
    float MaxDistance, long WorldVersion, bool Dirty)
{
    public static ChunkPlanKey Of(
        in Vec3 eye, float yaw, float pitch, float fov, float aspect,
        in ChunkStreamOptions options, int chunkSize, long worldVersion, bool dirty)
        => new(eye.X, eye.Y, eye.Z, yaw, pitch, fov, aspect,
            chunkSize, options.HorizontalChunks, options.VerticalChunks, options.MaxVisibleChunks,
            options.MaxDistance, worldVersion, dirty);
}

/// <summary>
/// 一次候选生成的二级拆分（只读观测，不参与任何判定）。
/// <para>四段对应 <see cref="ChunkVisibility.Plan"/> 里真正花时间的四块；<see cref="Other"/> 是它们
/// 没解释掉的部分（列内记账、循环控制等）——差额为正是信息，说明还有未归段的代码。</para>
/// <para><see cref="Marks"/> 是本次记录实际发出的 <see cref="Stopwatch.GetTimestamp"/> 次数，
/// 供调用方按实测单次成本折算二级计时自身开销（不假定它可忽略）。</para>
/// <para>四段计时受采样门控（<see cref="ChunkVisibility.TimingSamplePeriod"/>）：未采样的拍
/// <see cref="Total"/> 为 0、四段为 0、<see cref="Marks"/> 为 0，但列数/候选数/几何通过数
/// 仍是本拍真值——计数不依赖时钟，采样与否都填。</para>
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
    long HeightTileMisses = 0,
    int HeightSegments = 0,
    int ResolvedColumns = 0)
{
    /// <summary>四段没覆盖的耗时（列内候选记账、循环控制等）。</summary>
    public TimeSpan Other => Total - Height - Frustum - Refine - Collect;

    /// <summary>
    /// 本拍解析出的高度段数（<see cref="HeightSpanSet.Count"/> 之和，仅统计真正做了高度查询的列）。
    /// <para>与 <see cref="Candidates"/> 不是同一口径：后者是「段 × 块」，本值是「段」。</para>
    /// </summary>
    public int Segments => HeightSegments;

    /// <summary>
    /// 真正做了解析的列数（通过配额早退 + 列级视锥后才去查高度）。视锥前置后它小于
    /// <see cref="Columns"/>；「块/列」「段/列」必须除它，除以枚举列数会把朝向外的空转列算进分母。
    /// </summary>
    public int ResolvedColumnCount => ResolvedColumns;
}

/// <summary>
/// <see cref="ChunkVisibility.Plan"/> 的可复用缓冲：候选条带跨帧复用（<see cref="Clear"/> 只置计数，
/// 不清数组——元素无引用），只有高水位首次到达时才扩容。
/// <para>这是「每帧 14.68 MB（容量 262,144 × 56 B）新分配 + 同量扩容搬移」的直接消除点：
/// 复用后稳态每帧大数组分配为 0；缓冲本身按 16 B/项（<see cref="DistanceCandidate"/>）常驻。</para>
/// <para>默认每线程一份（<see cref="ChunkVisibility"/> 内部持有）；也允许调用方显式传入，
/// 以便同一线程上做隔离对照（自检/性能取证），不共享采样节拍。</para>
/// </summary>
public sealed class ChunkVisibilityScratch
{
    private const int InitialCapacity = 256;

    internal DistanceCandidate[] Items = new DistanceCandidate[InitialCapacity];
    internal int Count;
    internal readonly DistanceTopKSelector Selector;
    internal PeriodicSamplingGate Sampling;

    // 列遍历序（近→远，严格按平面距离平方）：配额早退依赖「先看到近列」才有意义——
    // 远角起遍历会把 farthestKept 一次播成窗对角，判据恒假。半径变化时才重排。
    internal int[] ColumnDx = Array.Empty<int>();
    internal int[] ColumnDz = Array.Empty<int>();
    internal int ColumnOrderCount;
    internal int ColumnOrderRadius = -1;

    // 保守候选域缓存：只随世界版本与分块参数变化（与相机朝向无关），稳态零成本。
    internal long ConservativeWorldVersion = long.MinValue;
    internal int ConservativeChunkSize;
    internal int ConservativeHorizontal;
    internal int ConservativeVertical;
    internal bool ConservativeValid;
    internal int ConservativeCandidates;
    internal int ConservativeNonEmptyColumns;
    internal int ConservativeEyeX;
    internal int ConservativeEyeZ;

    private readonly struct ColumnCell
    {
        public readonly int Dx;
        public readonly int Dz;
        public readonly int D2;

        public ColumnCell(int dx, int dz)
        {
            Dx = dx;
            Dz = dz;
            D2 = dx * dx + dz * dz;
        }
    }

    private static readonly Comparison<ColumnCell> ByPlanarDistance = static (a, b) =>
    {
        int byDistance = a.D2.CompareTo(b.D2);
        if (byDistance != 0) return byDistance;
        int byRow = a.Dz.CompareTo(b.Dz);
        return byRow != 0 ? byRow : a.Dx.CompareTo(b.Dx);
    };

    public ChunkVisibilityScratch(int bucketCount = DistanceTopKSelector.DefaultBucketCount)
    {
        Selector = new DistanceTopKSelector(bucketCount);
        Sampling = new PeriodicSamplingGate();
    }

    /// <summary>
    /// 按 <paramref name="radius"/> 生成/复用列遍历序：全部列按「平面距离平方 → dz → dx」升序。
    /// <para>严格距离序让配额填满时的 <c>farthestKept</c> 恰好是第 K 项的平面距离，之后的列
    /// 一旦更远就立刻被剪掉；不再出现「同一 Chebyshev 环的远角把半径撑大」的残余。</para>
    /// </summary>
    internal void EnsureColumnOrder(int radius)
    {
        if (radius == ColumnOrderRadius) return;

        int side = 2 * radius + 1;
        int total = side * side;
        if (ColumnDx.Length < total)
        {
            ColumnDx = new int[total];
            ColumnDz = new int[total];
        }

        var cells = new ColumnCell[total];
        int n = 0;
        for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++)
                cells[n++] = new ColumnCell(dx, dz);

        Array.Sort(cells, ByPlanarDistance);
        for (int i = 0; i < total; i++)
        {
            ColumnDx[i] = cells[i].Dx;
            ColumnDz[i] = cells[i].Dz;
        }

        ColumnOrderCount = total;
        ColumnOrderRadius = radius;
    }

    /// <summary>已复用的候选缓冲容量（项数）；稳态不再增长即说明没有每帧分配。</summary>
    public int Capacity => Items.Length;

    /// <summary>
    /// 让下一次 <see cref="ChunkVisibility.Plan"/> 一定采集四段计时（随后回到固定节拍）。
    /// 供取证时把采样拍对齐到「缓冲已到高水位」的稳态帧，避免把冷启动开销当成稳态成本。
    /// </summary>
    public void ForceNextSample() => Sampling.Reset();

    internal void Clear() => Count = 0;

    internal void Add(in DistanceCandidate item)
    {
        if (Count == Items.Length)
            Array.Resize(ref Items, Items.Length * 2);
        Items[Count++] = item;
    }
}

/// <summary>
/// 分块可见性规划：候选域枚举 + 视锥剔除 + 距离上限 + 近→远 Top-K 选择 + 限额截断 + 保守渲染域。
/// <para>纯计算：输入只有眼点/视锥/分块参数（可选高度提示），输出 <see cref="ChunkStreamSnapshot"/>;
/// 不读取世界内容、不持有版本或脏块状态。跨帧只复用候选缓冲（<see cref="ChunkVisibilityScratch"/>），
/// 输出集合仍每次新建——快照持有者不会看到下一帧把上一帧的列表改掉。</para>
/// <para>垂直候选域不再只枚举眼点所在区块的邻域：并入高度源给出的内容带，从结构上保证「脚下地表」
/// 进入候选集（1 cm 世界里眼点比地表高约 1.6 m ≈ 10 个 16 cm 区块）。内容带可以是单个区间
/// （旧入口，包成 1 段）或 <see cref="HeightSpanSet"/> 的分层段集合——后者让「段间实心岩层」
/// 不进候选域，是候选数唯一的乘法点。</para>
/// <para>候选<b>计数</b>口径（2026-11-12 起）：只统计「列级视锥通过 × 内容段集合」解析出的块数，
/// 因此与朝向有关；视锥外的列不再做高度查询，也不再计入候选数。逐列顺序是中心→外环，
/// 配额填满后，平面距离超过 <c>farthestKept</c> 的列会在高度查询与逐块判定之前被剪掉。</para>
/// <para>列级求交按 6 个半空间的「最大支撑 ≥ D」解出 Y 上的单侧界（<see cref="TryColumnRange"/>，O(1)），
/// 再与各段各夹一次（段数 1–4），区间外的块必然通不过 <see cref="Frustum.Intersects"/>，无需访问。</para>
/// <para>近→远不再「全量排序后截断」：几何通过项写入复用缓冲后交给 <see cref="DistanceTopKSelector"/>
/// 做有界 Top-K（4096 桶直方图 + 边界桶排序），结果与全排序取前 K 逐项一致。</para>
/// <para>诊断集合按需采集（<c>captureDiagnostics</c>）：热路径只计数量，不分配候选/几何通过坐标表；
/// 只有取证路径显式要求时才物化集合。四段计时同样受门控——显式诊断每拍都采，否则每
/// <see cref="TimingSamplePeriod"/> 拍采 1 拍。</para>
/// </summary>
public static class ChunkVisibility
{
    /// <summary>四段计时的采样节拍：每 N 拍采 1 拍（省 ≈98.3% 取样，仍保留周期性归因样本）。</summary>
    public const int TimingSamplePeriod = PeriodicSamplingGate.DefaultPeriod;

    /// <summary>水平 footprint → 可能非空气的高度范围（cm）。为 null 时退化为眼点邻域枚举。</summary>
    /// <remarks>旧单区间入口；内部包成 1 段 <see cref="HeightSpanSet"/>，语义与改前逐值一致。</remarks>
    public delegate HeightSpan HeightSpanQuery(float minX, float minZ, float maxX, float maxZ);

    /// <summary>水平 footprint → 可能非空气的若干互不相接垂直区间（cm）。为 null 时退化为眼点邻域枚举。</summary>
    /// <remarks>候选域按段枚举：段间实心岩层不进候选；包络仍由各段并集给出，与单区间包络一致。</remarks>
    public delegate HeightSpanSet HeightSpanSetQuery(float minX, float minZ, float maxX, float maxZ);

    // 每线程一份复用缓冲：帧链固定在 UI 线程，稳态因此零大数组分配；工作线程各自持有，互不覆盖。
    [ThreadStatic] private static ChunkVisibilityScratch? t_threadScratch;

    private static ChunkVisibilityScratch ThreadScratch => t_threadScratch ??= new ChunkVisibilityScratch();

    /// <param name="heightSpan">高度带查询；必须是纯函数（同输入同输出，不携带跨帧可变状态）。</param>
    /// <param name="captureDiagnostics">true ⇒ 填充候选/几何通过坐标表供取证，且本拍一定采集计时；false ⇒ 只计数量（热路径）。</param>
    public static ChunkStreamSnapshot Plan(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanQuery? heightSpan = null, bool captureDiagnostics = true)
    {
        CandidatePhaseTiming ignored = default;
        return PlanCore(eye, frustum, options, chunkSize, null, heightSpan, captureDiagnostics, ref ignored, ThreadScratch);
    }

    /// <summary>
    /// 同 <see cref="Plan(in Vec3, in Frustum, in ChunkStreamOptions, int, HeightSpanQuery?, bool)"/>，
    /// 额外回填候选生成的四段耗时与计数；<b>只读观测，不改变任何判定与输出</b>。
    /// </summary>
    public static ChunkStreamSnapshot Plan(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanQuery? heightSpan, bool captureDiagnostics, ref CandidatePhaseTiming timing)
        => PlanCore(eye, frustum, options, chunkSize, null, heightSpan, captureDiagnostics, ref timing, ThreadScratch);

    /// <summary>
    /// 同 <see cref="Plan(in Vec3, in Frustum, in ChunkStreamOptions, int, HeightSpanQuery?, bool, ref CandidatePhaseTiming)"/>，
    /// 显式指定复用缓冲（<paramref name="scratch"/> 非线程共享，可用于同线程隔离对照）。
    /// </summary>
    public static ChunkStreamSnapshot Plan(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanQuery? heightSpan, bool captureDiagnostics, ref CandidatePhaseTiming timing,
        ChunkVisibilityScratch scratch)
        => PlanCore(eye, frustum, options, chunkSize, null, heightSpan, captureDiagnostics, ref timing, scratch);

    /// <summary>
    /// 段集合入口：候选域按 <see cref="HeightSpanSet"/> 逐段枚举（段间空档不进候选）。
    /// <para>空集合 ⇒ 该列没有内容（与旧单区间的空区间同义），绝不把整列当候选。</para>
    /// <para>需要默认（眼点邻域）时用不带高度查询的重载；本重载的查询参数不可为 null。</para>
    /// </summary>
    public static ChunkStreamSnapshot Plan(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanSetQuery heightSpanSet, bool captureDiagnostics = true)
    {
        ArgumentNullException.ThrowIfNull(heightSpanSet);
        CandidatePhaseTiming ignored = default;
        return PlanCore(eye, frustum, options, chunkSize, heightSpanSet, null, captureDiagnostics, ref ignored, ThreadScratch);
    }

    /// <summary>
    /// 段集合入口 + 四段耗时回填（<see cref="Plan(in Vec3, in Frustum, in ChunkStreamOptions, int, HeightSpanSetQuery, bool)"/> 的计时版）。
    /// <para><b>只读观测</b>，不改变任何判定与输出。单独命名而不是加 <c>Plan</c> 重载：
    /// 传 <c>null</c> 的旧调用会与单区间计时重载产生二义性（探针 <c>ReplanCandidatePhase</c> 即属此类）。</para>
    /// </summary>
    public static ChunkStreamSnapshot PlanSpanSet(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanSetQuery heightSpanSet, bool captureDiagnostics, ref CandidatePhaseTiming timing)
    {
        ArgumentNullException.ThrowIfNull(heightSpanSet);
        return PlanCore(eye, frustum, options, chunkSize, heightSpanSet, null, captureDiagnostics, ref timing, ThreadScratch);
    }

    /// <summary>
    /// 与相机朝向无关的保守候选域（<b>视锥前置之前的口径</b>）：水平窗内全部列 × 内容段。
    /// <para>历史基线 90,507（16cm）/ 1,257,403（单区间）即此口径，可与旧版本直接对比；
    /// 视锥前置后热路径只解析视锥内的列，故这个量必须单独取，不能用热路径计数代替。</para>
    /// </summary>
    public readonly record struct CandidateDomain(int Candidates, int NonEmptyColumns);

    /// <summary>
    /// 计算/复用保守候选域。只随 (世界版本, 眼点所在列, chunkSize, 水平/垂直半径) 变化 —— 与朝向无关，
    /// 因此按世界版本缓存：稳态零成本，世界编辑后重算一次（窗内每列一次高度查询）。
    /// </summary>
    public static CandidateDomain CountConservativeDomain(
        in Vec3 eye, in ChunkStreamOptions options, int chunkSize,
        HeightSpanSetQuery heightSpanSet, long worldVersion)
    {
        ArgumentNullException.ThrowIfNull(heightSpanSet);

        var scratch = ThreadScratch;
        var eyeChunk = ChunkCoord.Of(eye, chunkSize);
        if (scratch.ConservativeValid
            && scratch.ConservativeWorldVersion == worldVersion
            && scratch.ConservativeChunkSize == chunkSize
            && scratch.ConservativeHorizontal == options.HorizontalChunks
            && scratch.ConservativeVertical == options.VerticalChunks
            && scratch.ConservativeEyeX == eyeChunk.X
            && scratch.ConservativeEyeZ == eyeChunk.Z)
        {
            return new CandidateDomain(scratch.ConservativeCandidates, scratch.ConservativeNonEmptyColumns);
        }

        int candidates = 0, nonEmpty = 0;
        int horizontal = options.HorizontalChunks;
        for (int dz = -horizontal; dz <= horizontal; dz++)
        {
            int minZ = ChunkSpace.ChunkOrigin(eyeChunk.Z + dz, chunkSize);
            for (int dx = -horizontal; dx <= horizontal; dx++)
            {
                int minX = ChunkSpace.ChunkOrigin(eyeChunk.X + dx, chunkSize);
                var bands = heightSpanSet(minX, minZ, minX + chunkSize - 1, minZ + chunkSize - 1);
                if (bands.IsEmpty)
                    continue;
                nonEmpty++;

                // 口径与 PlanCore 的 candidateCount 一致：按「段 × 块」累加，不是按段数。
                for (int band = 0; band < bands.Count; band++)
                {
                    var segment = bands[band];
                    int segCy0 = ChunkSpace.ChunkIndex(segment.MinY, chunkSize);
                    int segCy1 = ChunkSpace.ChunkIndex(segment.MaxY, chunkSize);
                    candidates += segCy1 - segCy0 + 1;
                }
            }
        }

        scratch.ConservativeWorldVersion = worldVersion;
        scratch.ConservativeChunkSize = chunkSize;
        scratch.ConservativeHorizontal = options.HorizontalChunks;
        scratch.ConservativeVertical = options.VerticalChunks;
        scratch.ConservativeCandidates = candidates;
        scratch.ConservativeNonEmptyColumns = nonEmpty;
        scratch.ConservativeEyeX = eyeChunk.X;
        scratch.ConservativeEyeZ = eyeChunk.Z;
        scratch.ConservativeValid = true;
        return new CandidateDomain(candidates, nonEmpty);
    }

    /// <summary>
    /// 唯一的实现体：<paramref name="setQuery"/> 与 <paramref name="spanQuery"/> 最多一个非 null
    /// （单区间入口在体内包成 1 段，不做额外分配）；两者都为 null ⇒ 眼点邻域枚举。
    /// </summary>
    private static ChunkStreamSnapshot PlanCore(
        in Vec3 eye, in Frustum frustum, in ChunkStreamOptions options, int chunkSize,
        HeightSpanSetQuery? setQuery, HeightSpanQuery? spanQuery,
        bool captureDiagnostics, ref CandidatePhaseTiming timing, ChunkVisibilityScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(scratch);

        // 统一采样门控：显式诊断强制采集，其余按固定节拍采样。非采样拍整个 Plan 不取一次时钟。
        bool sample = scratch.Sampling.ShouldSample(captureDiagnostics);
        long planStart = sample ? Stopwatch.GetTimestamp() : 0L;

        var heightClock = new PhaseClock(sample);
        var frustumClock = new PhaseClock(sample);
        var refineClock = new PhaseClock(sample);
        var collectClock = new PhaseClock(sample);

        int columns = 0, geometryTests = 0, geometryPassed = 0, segments = 0, resolvedColumns = 0;

        int horizontal = Math.Max(0, options.HorizontalChunks);
        int vertical = Math.Max(1, options.VerticalChunks);
        var eyeChunk = ChunkCoord.Of(eye, chunkSize);

        int maxVisible = options.MaxVisibleChunks > 0 ? options.MaxVisibleChunks : int.MaxValue;
        int candidateCount = 0;
        var candidates = captureDiagnostics ? new List<ChunkCoord>() : null;

        // 候选条带跨帧复用：只置计数，不清数组（<see cref="DistanceCandidate"/> 不含引用）。
        scratch.Clear();
        float minDistance = float.PositiveInfinity;
        float maxDistance = float.NegativeInfinity;

        Aabb streamBounds = default;
        bool hasBounds = false;

        // 配额一旦填满，只对「水平距离不比方块中心更远」的 footprint 做视锥测试：
        // footprint 的水平距离是块中心距离的下界，所以不会漏掉更近的块，同时省掉绝大多数平面测试。
        // 判据同一把尺子：左侧是列的 XZ 平面距离，farthestKept 也只由录取块的 XZ 平面距离取最大值
        // （不能用 frustum.DistanceTo —— 斜视时含垂直分量，会把「本应剪掉」的远块放进来）。
        bool quotaFilled = false;
        float farthestKept = float.PositiveInfinity;
        float maxPlanarOfKept = 0f;

        // 半空间与列无关：每次 Plan 只导出一次，列级求交复用（避免逐列 stackalloc + 拷贝）。
        Span<Frustum.HalfSpace> planes = stackalloc Frustum.HalfSpace[6];
        frustum.CopyHalfSpaces(planes);

        // 列遍历序：按平面距离严格升序（见 ChunkVisibilityScratch.EnsureColumnOrder）。
        // 近列先入录取集，配额填满时 farthestKept 才是「第 K 项的界」；
        // 旧的「从 (-h,-h) 起逐行扫描」会让首列把 farthestKept 播成窗对角（≈√2·h·chunkSize），
        // 于是 `planarDistance > farthestKept` 在窗内恒假，早退一次也不生效。
        scratch.EnsureColumnOrder(horizontal);
        int orderCount = scratch.ColumnOrderCount;
        var orderDx = scratch.ColumnDx;
        var orderDz = scratch.ColumnDz;

        for (int order = 0; order < orderCount; order++)
        {
            int dx = orderDx[order];
            int dz = orderDz[order];
            int cx = eyeChunk.X + dx;
            int cz = eyeChunk.Z + dz;
            columns++;

            int minX = ChunkSpace.ChunkOrigin(cx, chunkSize);
            int minZ = ChunkSpace.ChunkOrigin(cz, chunkSize);
            int maxX = minX + chunkSize - 1;
            int maxZ = minZ + chunkSize - 1;

            float planarDistance = MathF.Sqrt(dx * dx + dz * dz) * chunkSize;

            // 配额已满且本列水平距离更远 ⇒ 列内所有块都不可能比已录取项更近：footprint 的平面距离
            // 是块心距离的下界。距离序保证这里一旦成立，后续所有列立即被剪掉。
            if (quotaFilled && planarDistance > farthestKept)
                continue;

            // 列级视锥剔除前置：TryColumnRange 只依赖半空间与 XZ footprint，不需要高度带。
            // 先剪视锥外的列，再对留下的列做高度查询（旧顺序让视锥外列白付一次查询）。
            frustumClock.Begin();
            bool columnIntersects = TryColumnRange(
                planes, minX, maxX, minZ, maxZ, chunkSize, out int rangeBottom, out int rangeTop);
            frustumClock.End();
            if (!columnIntersects)
                continue;

            resolvedColumns++;

            // 候选带：段集合（单区间入口在这里包成 1 段，语义与改前逐值一致）。
            HeightSpanSet bands;
            if (setQuery != null)
            {
                heightClock.Begin();
                bands = setQuery(minX, minZ, maxX, maxZ);
                heightClock.End();
                if (bands.IsEmpty)
                    continue; // 空集合 = 该列没有内容，与旧「空区间」同义
            }
            else if (spanQuery != null)
            {
                // 有内容高度带 ⇒ 只枚举可能非空气的分块（空列直接跳过）。
                // 不用眼点邻域兜底：眼点周围全是空气，按距离排序会挤掉脚下的地表（tris=0 的来源）。
                heightClock.Begin();
                var span = spanQuery(minX, minZ, maxX, maxZ);
                heightClock.End();
                if (span.IsEmpty)
                    continue;
                bands = HeightSpanSet.Of(span);
            }
            else
            {
                // 无高度提示：退化为眼点所在层邻域（1 段）。
                bands = HeightSpanSet.Of(
                    ChunkSpace.ChunkOrigin(eyeChunk.Y - vertical, chunkSize),
                    ChunkSpace.ChunkOrigin(eyeChunk.Y + vertical, chunkSize) + chunkSize - 1);
            }

            int bandCount = bands.Count;
            segments += bandCount;

            // 一列内各段各块包围盒的并集就是该段所在列盒：候选计数与保守渲染域逐段解析累加，
            // 与逐块 Union 逐字节一致，但不产生逐块访问。段间空档不计候选；
            // 保守渲染域仍取各段并集的包络，与旧单区间包络逐值一致。
            for (int band = 0; band < bandCount; band++)
            {
                var segment = bands[band];
                int segCy0 = ChunkSpace.ChunkIndex(segment.MinY, chunkSize);
                int segCy1 = ChunkSpace.ChunkIndex(segment.MaxY, chunkSize);

                candidateCount += segCy1 - segCy0 + 1;

                var bandBounds = new Aabb(
                    minX, ChunkSpace.ChunkOrigin(segCy0, chunkSize), minZ,
                    maxX, ChunkSpace.ChunkOrigin(segCy1, chunkSize) + chunkSize - 1, maxZ);
                streamBounds = hasBounds ? Union(streamBounds, bandBounds) : bandBounds;
                hasBounds = true;

                // 候选集合是「候选域全集」：取证路径按定义物化整段，热路径不分配。
                if (candidates != null)
                {
                    for (int cy = segCy0; cy <= segCy1; cy++)
                        candidates.Add(new ChunkCoord(cx, cy, cz));
                }
            }

            // 段 ∩ [rangeBottom, rangeTop]：逐段子区间（1–4 段），仍不引入逐块开销。
            // 先判「有没有子区间」，让整列都在区间外的列不白记两次取样（refine 段只度量逐块循环）。
            // 区间只保证覆盖（两端各含一个区块余量），精确判定交给逐块 Intersects。
            bool anyBand = false;
            for (int band = 0; band < bandCount; band++)
            {
                var segment = bands[band];
                if (Math.Max(ChunkSpace.ChunkIndex(segment.MinY, chunkSize), rangeBottom)
                    <= Math.Min(ChunkSpace.ChunkIndex(segment.MaxY, chunkSize), rangeTop))
                {
                    anyBand = true;
                    break;
                }
            }

            if (!anyBand)
                continue;

            refineClock.Begin();
            for (int band = 0; band < bandCount; band++)
            {
                var segment = bands[band];
                int top = Math.Min(ChunkSpace.ChunkIndex(segment.MaxY, chunkSize), rangeTop);
                int bottom = Math.Max(ChunkSpace.ChunkIndex(segment.MinY, chunkSize), rangeBottom);
                if (bottom > top)
                    continue;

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

                    scratch.Add(new DistanceCandidate(coord, distance));
                    if (distance < minDistance) minDistance = distance;
                    if (distance > maxDistance) maxDistance = distance;

                    // 配额填满那一刻，前 maxVisible 项内的最大水平距离就是 farthestKept——
                    // 与「填满后回扫已录取项」逐值一致，但不必把水平距离存进候选缓冲。
                    if (!quotaFilled)
                    {
                        if (planarDistance > maxPlanarOfKept) maxPlanarOfKept = planarDistance;
                        if (scratch.Count >= maxVisible)
                        {
                            quotaFilled = true;
                            farthestKept = maxPlanarOfKept;
                        }
                    }
                }
            }

            refineClock.End();
        }

        // 结果收集与写表：Top-K 选择 + 可见集三张表。
        collectClock.Begin();

        // 配额截断前的几何通过数：与可见集合同一次枚举，口径与旧实现一致（不是实际入表数）。
        int admittedCount = scratch.Count;

        List<ChunkCoord>? admittedChunks = null;
        if (captureDiagnostics)
        {
            admittedChunks = new List<ChunkCoord>(admittedCount);
            for (int i = 0; i < admittedCount; i++)
                admittedChunks.Add(scratch.Items[i].Coord);
        }

        // 近→远：渲染与流式都按此顺序消费，保证先看到近处数据。
        // 只选「距离 + Key」全序最小的 take 项（4096 桶直方图），不再对全部几何通过项排序。
        int take = Math.Min(admittedCount, maxVisible);
        var selected = scratch.Selector.Select(scratch.Items, admittedCount, take, minDistance, maxDistance);

        var visibleChunks = new List<ChunkCoord>(take);
        var visibleBounds = new List<Aabb>(take);
        var visibleCenters = new List<Vec3>(take);
        for (int i = 0; i < selected.Length; i++)
        {
            var coord = selected[i].Coord;
            var bounds = coord.Bounds(chunkSize);
            visibleChunks.Add(coord);
            visibleBounds.Add(bounds);
            visibleCenters.Add(new Vec3(
                (bounds.MinX + bounds.MaxX) * 0.5f,
                (bounds.MinY + bounds.MaxY) * 0.5f,
                (bounds.MinZ + bounds.MaxZ) * 0.5f));
        }

        collectClock.End();

        // 保守渲染域 = 实际解析过的候选列的并集（视锥前置后与朝向相关；射线只会进入这些列）。
        if (!hasBounds)
        {
            int eyeX = ChunkSpace.ToVoxelX(eye), eyeY = ChunkSpace.ToVoxelY(eye), eyeZ = ChunkSpace.ToVoxelZ(eye);
            streamBounds = new Aabb(eyeX, eyeY, eyeZ, eyeX, eyeY, eyeZ);
        }

        var snapshot = new ChunkStreamSnapshot(
            visibleChunks, streamBounds, candidateCount, visibleBounds, visibleCenters, frustum,
            candidates, admittedChunks, admittedCount);

        // 二级拆分：只回填观测值，不影响上面的任何判定与输出；未采样拍的时间量全为 0。
        timing = new CandidatePhaseTiming(
            heightClock.Elapsed,
            frustumClock.Elapsed,
            refineClock.Elapsed,
            collectClock.Elapsed,
            sample ? Stopwatch.GetElapsedTime(planStart) : TimeSpan.Zero,
            columns, candidateCount, geometryTests, geometryPassed,
            heightClock.Marks + frustumClock.Marks + refineClock.Marks + collectClock.Marks,
            HeightSegments: segments,
            ResolvedColumns: resolvedColumns);
        return snapshot;
    }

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
