namespace Modules.Hardware.Graphics;

/// <summary>
/// 一次交付判定的结论（三态）。
/// <para>取消不是第四态：与 <c>Modules.Threading.DeadlineDisposition</c> 同口径——取消由
/// <see cref="FrameDeliveryRecord.Canceled"/> 独立标志承载，否则「外部取消」会污染
/// 「判据拒绝」的分子。</para>
/// </summary>
public enum FrameDeliveryOutcome
{
    /// <summary>帧与请求同期，可以交给这张卡。</summary>
    Delivered = 0,

    /// <summary>未就绪/积压/错位：本拍<b>未完成</b>（下一拍再来），不是失败。</summary>
    NotReady = 1,

    /// <summary>判据拒绝（真实故障）：本拍失败，按节奏预算进冷却。</summary>
    Rejected = 2,
}

/// <summary>节奏问题的升级档（与既有瞬态预算同义，落在这里作为交付面的唯一口径）。</summary>
public enum FrameDeliveryEscalation
{
    /// <summary>本轮仍按「下一拍再来」处置。</summary>
    Retry = 0,

    /// <summary>连续未就绪到达软限：一次性降级（记一条降级并进冷却）。</summary>
    Degrade = 1,

    /// <summary>连续未就绪到达硬限：按失败处置（同样进冷却，不再无条件重试）。</summary>
    Fail = 2,
}

/// <summary>
/// 交付准入声明：在途宽限、冷却时长、节奏软/硬限、每拍每尺寸槽额度与留账容量。
/// <para>数值一律由宿主显式给出（本工程不内置业务数字）；<see cref="SlotItemsPerBeat"/> 是
/// 「调用方未提供端口容量」时的回退值。容量唯一真源 = 设备侧回读深度（经
/// <see cref="FrameDeliveryLedger.ReserveSlots(string, int, int, out int)"/> 显式传入）。
/// 额度必须按尺寸槽：设备侧的离屏目标与回读 FIFO 都是**每尺寸槽**的资源
///（<c>SurfaceFrameDeviceHost.SlotReadbackCapacity</c> 即该槽深度），预热也要求同一槽在
/// 预热上限内拿到下一拍。按角色合并会让一个窗口的所有尺寸槽共享同一份额度，
/// 大部分槽等不到第二拍 ⇒ 预热永不结束（warm-stall）。节奏/冷却/在途另行按
/// 「域|角色|内容」记账，两者不得混用。</para>
/// </summary>
public readonly record struct FrameDeliveryOptions(
    int InFlightGraceMs = 500,
    int CooldownMs = 2000,
    int SoftLimit = 3,
    int HardLimit = 8,
    int SlotWindowMs = 1000,
    int SlotItemsPerBeat = 1,
    int RecentCapacity = 64);

/// <summary>
/// 一次交付判定的事实（可复算）：序号、请求 token、车道标签、交付代次、结论、原因与取消标志。
/// </summary>
public readonly record struct FrameDeliveryRecord(
    long Sequence,
    string Token,
    string Lane,
    long Generation,
    FrameDeliveryOutcome Outcome,
    string? Reason,
    bool Canceled);

/// <summary>交付面累计计数（诊断投影；与本类的留账同源）。</summary>
public readonly record struct FrameDeliveryTally(
    long Delivered,
    long NotReady,
    long Rejected,
    long Cancelled,
    long Mismatched,
    long SlotThrottled);

/// <summary>
/// 帧交付账本：<b>token 交付与提交准入的唯一真值</b>。
/// <para>回答三个问题，且只在这里回答：</para>
/// <para>1. 这一帧属于哪一拍、能不能交给当前请求（<see cref="Claims"/> + <see cref="NoteDelivered"/>）；</para>
/// <para>2. 该键此刻能不能再提交（<see cref="InCooldown"/> / <see cref="InFlightBlocks"/>，
/// 替代自建的在途闸与降级冷却）；</para>
/// <para>3. 本拍该尺寸槽还能提交几张、从第几张开始轮转（<see cref="ReserveSlots"/>，
/// 替代自建的槽窗口与提交游标）。</para>
/// <para>取消不进失败分子：<see cref="NoteCancelled"/> 记 <see cref="FrameDeliveryOutcome.NotReady"/>
/// + 取消标志与归因（<c>canceled:&lt;相位&gt;</c>），与 <c>DeadlineObservation</c> 的
/// 「取消由独立标志承载」同一口径。</para>
/// <para>线程安全；实例态（本类型不自持全局实例，由宿主决定持有一份还是按域多份）。</para>
/// </summary>
public sealed class FrameDeliveryLedger
{
    private sealed class SlotState
    {
        /// <summary>该槽额度所属的「compose 帧」号（每帧重置；同尺寸多卡轮转提交，提交数对齐回读 FIFO 深度）。</summary>
        public long FrameId;
        public long WindowStartMs;
        public int Used;
        public int Cursor;
    }

    /// <summary>连续未就绪计数（按 compose 帧去重：同一帧内多个同内容键的卡各自未就绪只算一拍）。</summary>
    private sealed class StreakState
    {
        /// <summary>最近一次计入连续数的 compose 帧号（0 = 尚未计入）。</summary>
        public long FrameId;
        public int Count;
    }

    /// <summary>compose 帧号：由合成器每帧 <see cref="BeginFrame"/> 递增；尺寸槽额度按它重置（不是按逐卡 RunOne 拍）。</summary>
    private long _frameId;

    /// <summary>进入一个新 compose 帧：本帧内尺寸槽额度从零开始计数。</summary>
    public void BeginFrame() => Interlocked.Increment(ref _frameId);

    private readonly object _gate = new();
    private readonly Dictionary<string, SlotState> _slots = new(StringComparer.Ordinal);
    private readonly Queue<FrameDeliveryRecord> _recent = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _inFlight =
        new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _cooldown =
        new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, StreakState> _streak =
        new(StringComparer.Ordinal);
    /// <summary>**已交付过**的节奏键（进程内永久）：首帧未兑现的卡不得进冷却，见 <see cref="NoteNotReady"/>。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _deliveredPacing =
        new(StringComparer.Ordinal);

    private readonly int _graceMs;
    private readonly int _cooldownMs;
    private readonly int _softLimit;
    private readonly int _hardLimit;
    private readonly int _slotWindowMs;
    private readonly int _slotItemsPerBeat;
    private readonly int _recentCapacity;

    /// <summary>连续计数表的回收上界（超过才做一次清扫；常态不产生额外扫描）。</summary>
    private const int StreakCapacity = 1024;

    private long _beat;
    private long _sequence;
    private long _generation;
    private long _delivered;
    private long _notReady;
    private long _rejected;
    private long _cancelled;
    private long _mismatched;
    private long _slotThrottled;
    private long _emptyTokenClaims;

    /// <summary>构造账本。</summary>
    /// <param name="options">准入声明（数值由宿主给）。</param>
    public FrameDeliveryLedger(FrameDeliveryOptions options)
    {
        _graceMs = Math.Max(0, options.InFlightGraceMs);
        _cooldownMs = Math.Max(0, options.CooldownMs);
        _softLimit = Math.Max(1, options.SoftLimit);
        _hardLimit = Math.Max(_softLimit, options.HardLimit);
        _slotWindowMs = Math.Max(0, options.SlotWindowMs);
        _slotItemsPerBeat = Math.Max(1, options.SlotItemsPerBeat);
        _recentCapacity = Math.Max(0, options.RecentCapacity);
    }

    /// <summary>拍号（每次 <see cref="BeginBeat"/> 前进一次）。</summary>
    public long Beat => Interlocked.Read(ref _beat);

    /// <summary>当前 compose 帧号（由 <see cref="BeginFrame"/> 推进；连续计数与槽额度都以它为「一拍」）。</summary>
    public long FrameId => Volatile.Read(ref _frameId);

    /// <summary>交付代次（每次成功交付前进一次，只增不减）。</summary>
    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>宽限（毫秒）。</summary>
    public int GraceMs => _graceMs;

    /// <summary>每拍每槽额度。</summary>
    public int SlotItemsPerBeat => _slotItemsPerBeat;

    /// <summary>累计计数投影。</summary>
    public FrameDeliveryTally Tally => new(
        Interlocked.Read(ref _delivered),
        Interlocked.Read(ref _notReady),
        Interlocked.Read(ref _rejected),
        Interlocked.Read(ref _cancelled),
        Interlocked.Read(ref _mismatched),
        Interlocked.Read(ref _slotThrottled));

    /// <summary>成功交付次数。</summary>
    public long Delivered => Interlocked.Read(ref _delivered);

    /// <summary>未完成（未就绪）次数。</summary>
    public long NotReady => Interlocked.Read(ref _notReady);

    /// <summary>判据拒绝（真实故障）次数。</summary>
    public long Rejected => Interlocked.Read(ref _rejected);

    /// <summary>被外部取消的一拍次数（未完成，不计失败）。</summary>
    public long Cancelled => Interlocked.Read(ref _cancelled);

    /// <summary>错帧次数（帧属于别的请求，拒收）。</summary>
    public long Mismatched => Interlocked.Read(ref _mismatched);

    /// <summary>因尺寸槽额度未获准的次数。</summary>
    public long SlotThrottled => Interlocked.Read(ref _slotThrottled);

    /// <summary>
    /// 「引擎未回填 frame token」而按兼容语义放行的次数（诊断可见化）。
    /// <para>判据本身保持既有的宽松语义（空 token 视为同一请求），但该路径必须可数，否则错帧缺口在日志里完全不可见。</para>
    /// </summary>
    public long EmptyTokenClaims => Interlocked.Read(ref _emptyTokenClaims);

    /// <summary>记一次空 token 放行（由交付判据的调用方在 frame token 为空时调用）。</summary>
    public void NoteEmptyTokenClaim() => Interlocked.Increment(ref _emptyTokenClaims);

    /// <summary>在途登记键数（含已过宽限未清理的）。</summary>
    public int InFlightCount => _inFlight.Count;

    /// <summary>仍在宽限期内、会阻塞同键重提交的键数。</summary>
    public int ActiveInFlightCount
    {
        get
        {
            var now = Environment.TickCount64;
            var active = 0;
            foreach (var pair in _inFlight)
            {
                if (now - pair.Value < _graceMs) active++;
            }

            return active;
        }
    }

    /// <summary>处于冷却期的键数。</summary>
    public int CooldownCount
    {
        get
        {
            var now = Environment.TickCount64;
            var cooling = 0;
            foreach (var pair in _cooldown)
            {
                if (now < pair.Value) cooling++;
            }

            return cooling;
        }
    }

    /// <summary>被跟踪的键数（在途 ∪ 冷却 ∪ 连续计数）。</summary>
    public int TrackedKeyCount
    {
        get
        {
            var keys = new HashSet<string>(_inFlight.Keys, StringComparer.Ordinal);
            keys.UnionWith(_cooldown.Keys);
            keys.UnionWith(_streak.Keys);
            return keys.Count;
        }
    }

    /// <summary>最近若干条交付事实（有界；按发生顺序）。</summary>
    public IReadOnlyList<FrameDeliveryRecord> Recent
    {
        get { lock (_gate) return _recent.ToArray(); }
    }

    /// <summary>
    /// 交付判据（<b>唯一实现</b>）：帧 token 为空属「引擎未回填」，沿用请求 token 的既有兼容语义；
    /// 否则要求逐字符相等。宁可不给，不要给错。
    /// </summary>
    public static bool Claims(string requestedToken, string? frameToken)
        => string.IsNullOrEmpty(frameToken)
           || string.Equals(frameToken, requestedToken, StringComparison.Ordinal);

    /// <summary>
    /// 交付判据（owner 优先版）：两侧 subject 都非空且相等 ⇒ 认领。
    /// <para>前提是泳道已按「卡」收敛（一卡一条回读 FIFO），读到的帧在构造上就是这张卡自己上一拍的提交；
    /// 它比当前请求旧一拍是流水线延迟（先读上一拍、再提交本拍），不是错帧。此时若仍要求内容 token 逐字符同期，
    /// 光照/背板版本每拍变化就会把所有帧判成「不是我的」，帧被读回却永远无人认领。
    /// subject 缺失时退回 <see cref="Claims(string,string)"/>：旧调用方与旧协议行为逐位不变。</para>
    /// </summary>
    public static bool Claims(
        string requestedToken, string? frameToken, string? requestedSubject, string? frameSubject)
        => (!string.IsNullOrEmpty(requestedSubject)
            && !string.IsNullOrEmpty(frameSubject)
            && string.Equals(requestedSubject, frameSubject, StringComparison.Ordinal))
           || Claims(requestedToken, frameToken);

    /// <summary>开启新的一拍（拍号前进）。</summary>
    public void BeginBeat()
    {
        Prune();
        Interlocked.Increment(ref _beat);
    }

    /// <summary>
    /// 过期键回收（**有界**）：在途超过宽限、冷却到期即移除；连续计数表超过上界时清理「既不在途也不冷却」的键。
    /// <para>此前两个判据只读不移除，失败过的内容键会永久留在账本里（长跑 + 多窗口 = 无界增长）。</para>
    /// </summary>
    public void Prune()
    {
        var now = Environment.TickCount64;
        foreach (var pair in _cooldown)
        {
            if (now >= pair.Value) _cooldown.TryRemove(pair.Key, out _);
        }

        foreach (var pair in _inFlight)
        {
            if (now - pair.Value >= _graceMs) _inFlight.TryRemove(pair.Key, out _);
        }

        if (_streak.Count <= StreakCapacity) return;
        foreach (var key in _streak.Keys)
        {
            if (_cooldown.ContainsKey(key) || _inFlight.ContainsKey(key)) continue;
            _streak.TryRemove(key, out _);
        }
    }

    /// <summary>该键是否处于冷却期（true ⇒ 本拍不得提交）。过期即回收，避免键只增不删。</summary>
    public bool InCooldown(string key)
    {
        if (!_cooldown.TryGetValue(key, out var until)) return false;
        if (Environment.TickCount64 < until) return true;
        _cooldown.TryRemove(key, out _);
        return false;
    }

    /// <summary>该键是否仍在在途宽限期内（true ⇒ 本拍不得重提交）。过期即回收。</summary>
    public bool InFlightBlocks(string key)
    {
        if (!_inFlight.TryGetValue(key, out var since)) return false;
        if (Environment.TickCount64 - since < _graceMs) return true;
        _inFlight.TryRemove(key, out _);
        return false;
    }

    /// <summary>
    /// 尺寸槽准入（唯一写点）：在窗口内按 <see cref="FrameDeliveryOptions.SlotItemsPerBeat"/> 给额度，
    /// 并推进轮转游标。<paramref name="startOrdinal"/> 是本拍应从第几张候选开始取（候选按本拍顺序编号）。
    /// <returns>本拍获准的卡数（0 ⇒ 该槽本拍不可提交）。</returns>
    /// </summary>
    public int ReserveSlots(string slotKey, int candidateCount, out int startOrdinal)
        => ReserveSlots(slotKey, candidateCount, _slotItemsPerBeat, out startOrdinal);

    /// <summary>
    /// 尺寸槽准入（唯一写点，**容量由调用方按端口上报给出**）：本拍该槽允许提交
    /// <paramref name="capacity"/> 张，与设备侧回读 FIFO 深度同源；<paramref name="capacity"/> ≤ 0
    /// 时回退到构造声明的 <see cref="FrameDeliveryOptions.SlotItemsPerBeat"/>。
    /// <para><paramref name="startOrdinal"/> 是本拍应从第几张候选开始取（候选按本拍顺序编号）。</para>
    /// <returns>本拍获准的卡数（0 ⇒ 该槽本拍不可提交）。</returns>
    /// </summary>
    public int ReserveSlots(string slotKey, int candidateCount, int capacity, out int startOrdinal)
    {
        startOrdinal = 0;
        if (candidateCount <= 0) return 0;

        var limit = capacity > 0 ? capacity : _slotItemsPerBeat;
        var now = Environment.TickCount64;
        var frame = Volatile.Read(ref _frameId);
        lock (_gate)
        {
            // 额度按**compose 帧**重置（本帧号变化即重置），每槽每帧最多放 SlotItemsPerBeat 张
            // （取 ≈ 回读 FIFO 深度），让同尺寸多卡轮转提交/读取，而不是逐卡 RunOne 每卡都算一拍、
            // 一拍把整槽全部堆进深度为 2 的回读 FIFO（装不下 ⇒ 多数卡本帧读不到自己的帧 ⇒ warm 不收口）。
            // 重置判据单源：只认 compose 帧号；时间窗仅作“调用方从未 BeginFrame”的兼容回退，
            // 避免同一份额度同时被两个时钟重置（双判据会让本帧额度被墙钟提前清零）。
            if (!_slots.TryGetValue(slotKey, out var state)
                || state.FrameId != frame
                || (frame == 0 && now - state.WindowStartMs >= _slotWindowMs))
            {
                state ??= new SlotState();
                state.FrameId = frame;
                state.WindowStartMs = now;
                state.Used = 0;
                _slots[slotKey] = state;
            }

            int remaining = Math.Max(0, limit - state.Used);
            int allowed = Math.Min(remaining, candidateCount);
            startOrdinal = state.Cursor % candidateCount;

            if (allowed > 0)
            {
                state.Used += allowed;
                // 游标按**实际获准数**前进：按满额度推进会跳过本拍未获额度的候选。
                state.Cursor = (startOrdinal + allowed) % candidateCount;
            }

            // 未获准的候选数（可见化：槽额度是否真的在挡人）。
            Interlocked.Add(ref _slotThrottled, candidateCount - allowed);

            return allowed;
        }
    }

    /// <summary>
    /// 成功交付：清在途与冷却、清零连续未就绪计数、代次前进。
    /// <para>两个键是两种作用域，不得合并：<paramref name="inFlightKey"/> = 交付身份（域|请求 token），
    /// <paramref name="pacingKey"/> = 节奏归属（域|角色|内容）。</para>
    /// </summary>
    public void NoteDelivered(string inFlightKey, string pacingKey, string token, string lane)
    {
        _inFlight.TryRemove(inFlightKey, out _);
        _cooldown.TryRemove(pacingKey, out _);
        _streak.TryRemove(pacingKey, out _);
        _deliveredPacing[pacingKey] = 1;
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _delivered);
        Record(token, lane, FrameDeliveryOutcome.Delivered, null, canceled: false);
    }

    /// <summary>
    /// 未就绪（含积压）：记在途、累加连续计数，按软/硬限给出升级档。
    /// <returns>升级档（调用方据此决定日志措辞与是否一次性降级）。</returns>
    /// </summary>
    public FrameDeliveryEscalation NoteNotReady(
        string inFlightKey, string pacingKey, string token, string lane, string? reason = null)
    {
        _inFlight[inFlightKey] = Environment.TickCount64;
        // 尚未交付过首帧的节奏键 = 仍在预热，不是「连续失败」：
        // 大面（如整窗 region_surface）首帧跨拍才回读得到，若按软限进冷却，冷却期内帧无人认领、
        // 冷却到期又从头开始，永远拿不到第二拍去读自己已回来的帧（R7 region 10/10 实测）。
        if (!_deliveredPacing.ContainsKey(pacingKey))
        {
            Interlocked.Increment(ref _notReady);
            Record(token, lane, FrameDeliveryOutcome.NotReady, reason, canceled: false);
            return FrameDeliveryEscalation.Retry;
        }

        int streak = BumpStreak(pacingKey);
        Interlocked.Increment(ref _notReady);
        Record(token, lane, FrameDeliveryOutcome.NotReady, reason, canceled: false);

        if (streak >= _hardLimit)
        {
            EnterCooldown(pacingKey);
            // 进入冷却即消化本轮连续数：否则冷却到期后第一拍再失败会立刻重新越限，
            // 2s 冷却退化为「永久冷却 + 每 2s 一次必失败试探」的吸收态（R7 region 10/10 实测）。
            _streak.TryRemove(pacingKey, out _);
            return FrameDeliveryEscalation.Fail;
        }

        if (streak >= _softLimit)
        {
            EnterCooldown(pacingKey);
            _streak.TryRemove(pacingKey, out _);
            return FrameDeliveryEscalation.Degrade;
        }

        return FrameDeliveryEscalation.Retry;
    }

    /// <summary>
    /// 连续未就绪计数（compose 帧级去重）：同一帧内同内容键的多张卡各自未就绪只算一拍。
    /// <para>为什么必须去重：节奏键是「域|角色|内容」，同料同角色的 N 张卡共享一行计数；
    /// 逐卡各加 1 会让「首拍全部延迟一帧」等价于「连续失败 N 拍」，N≥软限时整组在同一帧被冷却，
    /// 而这批卡其实从未获得过第二拍读取自己已回来帧的机会。</para>
    /// </summary>
    private int BumpStreak(string pacingKey)
    {
        var frame = Volatile.Read(ref _frameId);
        var state = _streak.GetOrAdd(pacingKey, static _ => new StreakState());
        lock (state)
        {
            // frame==0 = 调用方未开 compose 帧（单测/直调），保持逐次累加的旧语义。
            if (frame == 0 || state.FrameId != frame)
            {
                state.FrameId = frame;
                state.Count++;
            }

            return state.Count;
        }
    }

    /// <summary>
    /// 首拍未完成（已提交、首帧尚未完成）：记一次未完成，但**不登记在途**、不动连续计数。
    /// <para>它不是「同 token 仍在渲染」：下一拍必须允许立刻提交，否则首帧会被
    /// <see cref="FrameDeliveryOptions.InFlightGraceMs"/>（500ms）拖住。</para>
    /// </summary>
    public void NotePending(string token, string lane, string? reason = null)
    {
        Interlocked.Increment(ref _notReady);
        Record(token, lane, FrameDeliveryOutcome.NotReady, reason, canceled: false);
    }

    /// <summary>
    /// 错帧（帧属于别的请求）：与未就绪同属「本拍未完成」，但单独计数（可见化，不静默吞帧）。
    /// </summary>
    public void NoteMismatch(string inFlightKey, string token, string lane)
    {
        _inFlight[inFlightKey] = Environment.TickCount64;
        Interlocked.Increment(ref _mismatched);
        Record(token, lane, FrameDeliveryOutcome.NotReady, "frame-token-mismatch", canceled: false);
    }

    /// <summary>
    /// 被外部取消的一拍：记为未完成并留账，<b>不计失败</b>、不进冷却、不动连续计数；
    /// 同时清在途（取消是外部意图，下一拍可以立刻重来）。
    /// </summary>
    /// <param name="phase">取消发生在哪一相位（留账归因，形如 <c>canceled:&lt;相位&gt;</c>）。</param>
    public void NoteCancelled(string inFlightKey, string token, string lane, string phase)
    {
        _inFlight.TryRemove(inFlightKey, out _);
        Interlocked.Increment(ref _cancelled);
        Record(token, lane, FrameDeliveryOutcome.NotReady, "canceled:" + phase, canceled: true);
    }

    /// <summary>
    /// 判据拒绝（真实故障）：留账，<b>不进冷却</b>。
    /// <para>冷却只由节奏升级到软/硬限时触发（<see cref="NoteNotReady"/>）：真实故障是判据判错，
    /// 用「等 2 秒再来」掩盖它只会让故障率失真。</para>
    /// </summary>
    public void NoteRejected(string token, string lane, string? reason = null)
    {
        Interlocked.Increment(ref _rejected);
        Record(token, lane, FrameDeliveryOutcome.Rejected, reason, canceled: false);
    }

    /// <summary>命中缓存/验证成功：只清退避状态，不计一次交付、不动代次。</summary>
    public void ClearBackoff(string inFlightKey, string pacingKey)
    {
        _inFlight.TryRemove(inFlightKey, out _);
        _cooldown.TryRemove(pacingKey, out _);
        _streak.TryRemove(pacingKey, out _);
    }

    /// <summary>
    /// 清运行态（在途/冷却/连续计数/槽窗口）；累计计数与留账保留（拒绝亦入账，试过什么可复算）。
    /// </summary>
    public void Reset()
    {
        _inFlight.Clear();
        _cooldown.Clear();
        _streak.Clear();
        lock (_gate) _slots.Clear();
    }

    private void EnterCooldown(string key) => _cooldown[key] = Environment.TickCount64 + _cooldownMs;

    private void Record(string token, string lane, FrameDeliveryOutcome outcome, string? reason, bool canceled)
    {
        var record = new FrameDeliveryRecord(
            Interlocked.Increment(ref _sequence), token, lane, Generation, outcome, reason, canceled);

        if (_recentCapacity == 0) return;

        lock (_gate)
        {
            _recent.Enqueue(record);
            while (_recent.Count > _recentCapacity) _recent.Dequeue();
        }
    }
}
