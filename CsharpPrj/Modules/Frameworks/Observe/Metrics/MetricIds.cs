namespace Modules.Observe.Metrics;

/// <summary>
/// 指标槽位：内置段枚举，下标即数组索引。禁止运行时拼接字符串，名字只在输出时查一次表。
/// <para>新增指标走 <see cref="MetricCatalog.Register"/>，不再改本枚举；登记返回的槽位值不在枚举定义内。</para>
/// </summary>
public enum MetricId
{
    /// <summary>碰撞查询读到的列占位数（solid() 语义）。</summary>
    CollideCellReads = 0,

    /// <summary>列高区间求值耗时（<c>TerrainHeightTiles.Query</c>）。</summary>
    HeightQuery = 1,

    /// <summary>角色仿真单帧推进耗时。</summary>
    SimTick = 2,

    /// <summary>当前帧可见区块数。</summary>
    ChunkVisible = 3,

    /// <summary>当前驻留（已流式）区块数。</summary>
    ChunkResident = 4,

    /// <summary>当前帧 ECS 区块实体数（可见集合投影，不等于“本帧提交数”）。</summary>
    ChunkEntities = 5,

    /// <summary>真正发生构建的网格耗时（缓存命中不计入；命中记在 <see cref="MeshLookup"/>）。</summary>
    MeshBuild = 6,

    /// <summary>网格预算用尽导致本帧提前收手的次数。</summary>
    MeshBudgetHit = 7,

    /// <summary>分块负载缓存命中次数。</summary>
    ChunkCacheHit = 8,

    /// <summary>分块负载缓存未命中次数。</summary>
    ChunkCacheMiss = 9,

    /// <summary>帧阶段：输入解析与视口尺寸。</summary>
    FrameInput = 10,

    /// <summary>帧阶段：可见性 + 网格流式提交（<c>ChunkMeshStreamer.Update</c>）。</summary>
    FrameStream = 11,

    /// <summary>帧阶段：ECS chunk 投影（<c>SyncVoxelChunks</c>）。</summary>
    FrameSync = 12,

    /// <summary>帧阶段：ECS 系统更新。</summary>
    FrameSystems = 13,

    /// <summary>帧阶段：帧级状态写入。</summary>
    FrameState = 14,

    /// <summary>帧阶段：Mesh 上屏渲染。</summary>
    FrameRender = 15,

    /// <summary>网格构建函数的缓存命中次数（未真正构建）。</summary>
    MeshLookup = 16,

    /// <summary>当前帧候选分块数（候选域枚举结果；与可见集合同一次采集）。</summary>
    ChunkCandidate = 17,

    /// <summary>当前帧几何通过（视锥 + 距离，配额截断前）的分块数。</summary>
    ChunkAdmitted = 18,

    /// <summary>当前已上传网格的分块数（“入网格”集合；不等于驻留集合）。</summary>
    ChunkMeshed = 19,

    // ── 同步协议 MVP：17 个 sync.*（追加段 20..36，名字/类型/下标与
    //    Modules\Sync\Observe\SyncObservationPoints.All 一一对应；禁止插队或改既有 id 语义） ──

    /// <summary>P01 一次完整握手的往返耗时。</summary>
    SyncHandshakeRtt = 20,

    /// <summary>P02 失败握手次数。</summary>
    SyncHandshakeFail = 21,

    /// <summary>P03 单条消息序列化耗时。</summary>
    SyncEncodeTime = 22,

    /// <summary>P04 单条消息反序列化耗时。</summary>
    SyncDecodeTime = 23,

    /// <summary>P05 每条消息的累计字节。</summary>
    SyncPayloadBytes = 24,

    /// <summary>P06 单条消息字节数（保留 last/min/max）。</summary>
    SyncMessageBytes = 25,

    /// <summary>P07 一个决策周期的状态提交耗时。</summary>
    SyncCommitTime = 26,

    /// <summary>P08 成功提交次数。</summary>
    SyncCommitCount = 27,

    /// <summary>P09 提交中止/回滚次数。</summary>
    SyncCommitAbort = 28,

    /// <summary>P10 重传次数。</summary>
    SyncRetransmitCount = 29,

    /// <summary>P11 窗口内 retransmit / send（万分之一定点）。</summary>
    SyncRetransmitRatio = 30,

    /// <summary>P12 最近一次成功提交的窗口序号。</summary>
    SyncWindowSeq = 31,

    /// <summary>P13 ACK 超时导致窗口未推进的次数。</summary>
    SyncWindowStall = 32,

    /// <summary>P14 当前未确认消息数。</summary>
    SyncInflightCount = 33,

    /// <summary>P15 心跳往返耗时。</summary>
    SyncHeartbeatRtt = 34,

    /// <summary>P16 心跳超时次数。</summary>
    SyncHeartbeatMiss = 35,

    /// <summary>P17 待发队列字节数。</summary>
    SyncQueueBytes = 36,

    // ── 帧尾口径补齐（追加段 37..39；禁止插队，下标即数组索引） ──

    /// <summary>
    /// 帧阶段：BindBackBuffer + 4x MSAA Resolve + Present（<c>frame.render</c> 之外的真实上屏成本）。
    /// <para>单位 ms；统计窗 = 上次 <see cref="MetricSession.Flush"/>/<see cref="MetricSession.Reset"/> 起；样本 = 每执行拍 1 个
    /// （<see cref="MetricSession.BeginFrame"/> 之后，含 SkipRender 拍）。</para>
    /// </summary>
    FramePresent = 37,

    /// <summary>
    /// 帧阶段：本拍空闲早退判定（最小化/遮挡/无脏/静止 → 跳过级别），计时包住 <c>TryBeginTick</c>。
    /// <para><b>样本数 = 尝试拍数</b>（含被整拍跳过、<see cref="MetricSession.BeginFrame"/> 未计数的拍），
    /// 恒 ≥ <see cref="MetricSession.Frames"/>。算 idle 占比时<b>分母只能用本指标自身的样本数</b>，
    /// 用 <see cref="MetricSession.Frames"/> 会系统性低估（跳过的拍进了分子、没进分母）。</para>
    /// </summary>
    FrameIdle = 38,

    /// <summary>
    /// UI 线程封送次数（跨线程/排队投递）。<b>窗口内累计</b>，含启动/命令面/自动起表探针，
    /// 不是「每帧封送数」：除以 <see cref="MetricSession.Frames"/> 得到的是不存在的量。
    /// <para>唯一可用读法：看本窗口是否为 0（帧内 0 次封送）；非 0 需回到调用点定位是哪条命令/探针。</para>
    /// </summary>
    FrameMarshal = 39,
}

/// <summary>指标类型：决定写入 cell 的方式（Counter 累加 / Gauge 水位置 / Histogram 分位）。</summary>
public enum MetricKind
{
    Counter,
    Gauge,
    Histogram,
}

/// <summary>
/// 指标目录：内置段（<see cref="MetricId"/> 枚举）的名字/类型固定，其余槽位由 <see cref="Register"/> 在装配期登记。
/// <para>槽位数组按 <see cref="Capacity"/> 一次预分配：登记只占用空槽，运行期不扩容、不分配；
/// 超出容量直接抛错，不做静默丢弃。</para>
/// <para>并发边界：登记只在装配期、采集开始前（<see cref="MetricSession.BeginFrame"/> 之前）单线程调用；
/// 采集侧无锁只读。登记先写名字/类型、最后写 <see cref="Count"/>，读侧以 <see cref="Count"/> 为界，
/// 因此看不到写了一半的槽位，也不存在「一边扩容一边读」的窗口。</para>
/// </summary>
public static class MetricCatalog
{
    /// <summary>槽位上限：内置 40 + 预留 88。登记只占空槽；超过即装配期失败。</summary>
    public const int Capacity = 128;

    private static readonly object RegistrationGate = new();

    private static readonly string[] BuiltinNames =
    {
        "collide.cellReads",
        "height.query",
        "sim.tick",
        "chunk.visible",
        "chunk.resident",
        "chunk.entities",
        "mesh.build",
        "mesh.budgetHit",
        "chunk.cacheHit",
        "chunk.cacheMiss",
        "frame.input",
        "frame.stream",
        "frame.sync",
        "frame.systems",
        "frame.state",
        "frame.render",
        "mesh.lookup",
        "chunk.candidate",
        "chunk.admitted",
        "chunk.meshed",
        "sync.handshake.rtt",
        "sync.handshake.fail",
        "sync.encode.time",
        "sync.decode.time",
        "sync.payload.bytes",
        "sync.message.bytes",
        "sync.commit.time",
        "sync.commit.count",
        "sync.commit.abort",
        "sync.retransmit.count",
        "sync.retransmit.ratio",
        "sync.window.seq",
        "sync.window.stall",
        "sync.inflight.count",
        "sync.heartbeat.rtt",
        "sync.heartbeat.miss",
        "sync.queue.bytes",
        "frame.present",
        "frame.idle",
        "frame.marshal",
    };

    private static readonly MetricKind[] BuiltinKinds =
    {
        MetricKind.Counter,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Gauge,
        MetricKind.Gauge,
        MetricKind.Gauge,
        MetricKind.Histogram,
        MetricKind.Counter,
        MetricKind.Counter,
        MetricKind.Counter,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Counter,
        MetricKind.Gauge,
        MetricKind.Gauge,
        MetricKind.Gauge,
        MetricKind.Histogram,
        MetricKind.Counter,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Counter,
        MetricKind.Gauge,
        MetricKind.Histogram,
        MetricKind.Counter,
        MetricKind.Counter,
        MetricKind.Counter,
        MetricKind.Gauge,
        MetricKind.Gauge,
        MetricKind.Counter,
        MetricKind.Gauge,
        MetricKind.Histogram,
        MetricKind.Counter,
        MetricKind.Gauge,
        MetricKind.Histogram,
        MetricKind.Histogram,
        MetricKind.Counter,
    };

    private static readonly string[] Names = new string[Capacity];
    private static readonly MetricKind[] Kinds = new MetricKind[Capacity];
    private static int _count;

    static MetricCatalog()
    {
        Array.Copy(BuiltinNames, Names, BuiltinNames.Length);
        Array.Copy(BuiltinKinds, Kinds, BuiltinKinds.Length);
        _count = BuiltinNames.Length;
    }

    /// <summary>指标总数 = 内置 40 + 已登记项；也是采集侧的可见边界。</summary>
    public static int Count => Volatile.Read(ref _count);

    /// <summary>
    /// 登记一个指标名，返回其槽位（下标即数组索引）。
    /// <para>同名同类型重复登记返回既有槽位（装配期可重入）；同名不同类型或超出 <see cref="Capacity"/> 直接抛错，不做静默覆盖/丢弃。</para>
    /// </summary>
    public static MetricId Register(string name, MetricKind kind)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("指标名不得为空。", nameof(name));

        lock (RegistrationGate)
        {
            int count = _count;
            for (int i = 0; i < count; i++)
            {
                if (!string.Equals(Names[i], name, StringComparison.Ordinal)) continue;
                if (Kinds[i] != kind)
                    throw new InvalidOperationException($"指标 '{name}' 已按 {Kinds[i]} 登记，不能再登记为 {kind}。");
                return (MetricId)i;
            }

            if (count >= Capacity)
                throw new InvalidOperationException($"指标目录已达容量上限 {Capacity}（'{name}' 无法登记）。");

            Names[count] = name;
            Kinds[count] = kind;
            // 直方图单元必须在本槽位可见前建好：Count 一旦推进，采集侧就可能写入该槽位。
            MetricSession.PrepareSlot((MetricId)count, kind);
            Volatile.Write(ref _count, count + 1);
            return (MetricId)count;
        }
    }

    public static string NameOf(MetricId id)
    {
        int index = (int)id;
        return (uint)index < (uint)Count ? Names[index] : id.ToString();
    }

    public static MetricKind KindOf(MetricId id)
    {
        int index = (int)id;
        return (uint)index < (uint)Count ? Kinds[index] : MetricKind.Counter;
    }
}
