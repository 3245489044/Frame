namespace Modules.Sync.Authority;

/// <summary>
/// 一个决策 tick 的显式输入：当前拍号。
/// <para>拍内顺序、钳制与取整都是协议契约，写死在 <see cref="AuthoritySteps"/> 的调用顺序里，不由入参携带。</para>
/// </summary>
internal readonly struct TickInputs
{
    public TickInputs(long tick)
    {
        Tick = tick;
    }

    /// <summary>本拍决策 tick。</summary>
    public long Tick { get; }
}

/// <summary>
/// 一拍内的临时物（不属于对外状态）：待应用接管队列、已到期批次、提交序号。
/// <para>以 <c>ref</c> 传给步函数，使“哪一步碰了拍内队列”在签名上可见。</para>
/// </summary>
internal struct TickScratch
{
    /// <summary>尚未到期/尚未丢弃的接管请求。</summary>
    public List<PendingTakeover> Pending;

    /// <summary>本 tick 到期的批次（复用同一列表，逐步清空）。</summary>
    public List<PendingTakeover> Due;

    /// <summary>单调提交序号（同 tick 内的确定性次级排序键）。</summary>
    public long NextSequence;

    /// <summary>创建空 scratch。</summary>
    public static TickScratch Create() => new()
    {
        Pending = new List<PendingTakeover>(),
        Due = new List<PendingTakeover>(),
        NextSequence = 0,
    };
}

/// <summary>槽类型；序号即同 tick 内的次级排序键（Guard 先于 Overcharge）。</summary>
internal enum TakeoverRank : byte
{
    Guard = 0,
    Overcharge = 1,
}

/// <summary>待应用的接管请求（权威内部队列项，不是协议消息类型）。</summary>
internal struct PendingTakeover
{
    public long TargetTick;
    public long Sequence;
    public TakeoverRank Rank;
    public int Slot;
}
