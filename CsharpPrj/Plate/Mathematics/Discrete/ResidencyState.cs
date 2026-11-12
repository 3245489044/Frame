namespace MathematicalAlgorithms.Discrete;

/// <summary>按层驻留态（02 §6.1）。<see cref="Stale"/> 是显式态，不再用「版本不等」隐式表达。</summary>
public enum ResidencyPhase
{
    /// <summary>未驻留（无内容需求）。</summary>
    Absent = 0,

    /// <summary>已请求、等待物化。</summary>
    Requested = 1,

    /// <summary>已物化（含级号：级变 ⇒ 旧网格失效）。</summary>
    Meshed = 2,

    /// <summary>物化失败（退避后经 <see cref="ResidencyEvent.Request"/> 重试）。</summary>
    Failed = 3,

    /// <summary>级变导致旧网格失效，等待按新级重建。</summary>
    Stale = 4,
}

/// <summary>驻留态触发事件（受控词；表驱动转移的唯一输入）。</summary>
public enum ResidencyEvent
{
    /// <summary>请求物化（也用于 <see cref="ResidencyPhase.Failed"/> 的退避重试）。</summary>
    Request = 0,

    /// <summary>物化成功。</summary>
    BuildSucceeded = 1,

    /// <summary>物化失败。</summary>
    BuildFailed = 2,

    /// <summary>淘汰（任一态都回 <see cref="ResidencyPhase.Absent"/>）。</summary>
    Evict = 3,

    /// <summary>级变：已物化的旧网格失效。</summary>
    LevelChanged = 4,
}

/// <summary>驻留身份 = 地址 + 版本；<b>版本含级号</b>（级变即递增）。</summary>
public readonly record struct ResidencyIdentity(ChunkAddress Address, long Version)
{
    /// <summary>换级：地址换到目标级并递增版本（同级则原样返回）；旧版本网格因此显式失效。</summary>
    public ResidencyIdentity WithLevel(int level)
        => Address.Level == level ? this : new ResidencyIdentity(Address.AtLevel(level), Version + 1);
}

/// <summary>一条驻留记录：身份 + 当前态。</summary>
public readonly record struct ResidencyEntry(ResidencyIdentity Identity, ResidencyPhase Phase);

/// <summary>
/// 一次状态推进的结果：<b>未命中也要可见</b>（不提供只返回 Phase 的便捷重载，否则「保持原态」会被静默吞掉）。
/// </summary>
/// <param name="Entry">推进后的记录。</param>
/// <param name="Matched">该 <c>(态, 事件)</c> 是否在转移表内。</param>
/// <param name="Escalated">本次是否触发升级（连续未命中达到 <see cref="ResidencyTransitionLedger.UnknownEscalationThreshold"/>）。</param>
public readonly record struct ResidencyTransition(ResidencyEntry Entry, bool Matched, bool Escalated);

/// <summary>
/// 驻留转移账：把「表内没有这条转移 ⇒ 保持原态」从静默默认变成可数事实。
/// <para><b>按实体记账</b>（键 = <see cref="ChunkAddress"/>）：阈值判的是「同一实体连续未命中」，
/// 全局计数会把不同实体的未命叠加起来，判据就失真了。账本只做点查，不遍历（不产生顺序语义）。</para>
/// <para>读取点：<see cref="UnknownTransitions"/>（累计）、<see cref="Escalations"/>（跨阈值次数）、
/// <see cref="ConsecutiveUnknown"/>（某实体当前连续次数）、<see cref="Escalated"/>（某实体当前是否升级）。</para>
/// <para>阈值 <see cref="UnknownEscalationThreshold"/>=2：同一实体连续两次未登记转移 ⇒ 语义已分叉，
/// 非 <see cref="ResidencyPhase.Absent"/>/<see cref="ResidencyPhase.Failed"/> 的态降级为
/// <see cref="ResidencyPhase.Failed"/>（显式失败 + 退避出口），不得继续冒充正常态。</para>
/// </summary>
public sealed class ResidencyTransitionLedger
{
    /// <summary>连续未命中升级阈值（判据值）。</summary>
    public const int UnknownEscalationThreshold = 2;

    private readonly Dictionary<ChunkAddress, int> _consecutive = new();

    /// <summary>累计未命中次数（全部实体）。</summary>
    public int UnknownTransitions { get; private set; }

    /// <summary>跨过阈值的次数（某实体第 2、4、6… 次连续未命中时各 +1）。</summary>
    public int Escalations { get; private set; }

    /// <summary>该实体当前连续未命中次数（一次命中即清零）。</summary>
    public int ConsecutiveUnknown(in ChunkAddress address)
        => _consecutive.TryGetValue(address, out int value) ? value : 0;

    /// <summary>该实体当前是否处于升级态。</summary>
    public bool Escalated(in ChunkAddress address)
        => ConsecutiveUnknown(address) >= UnknownEscalationThreshold;

    internal void RecordMatched(in ChunkAddress address) => _consecutive.Remove(address);

    internal bool RecordUnknown(in ChunkAddress address)
    {
        int consecutive = ConsecutiveUnknown(address) + 1;
        _consecutive[address] = consecutive;
        UnknownTransitions++;
        if (consecutive % UnknownEscalationThreshold == 0)
            Escalations++;
        return consecutive >= UnknownEscalationThreshold;
    }
}

/// <summary>
/// 驻留态机（表驱动）：<c>Absent→Requested→Meshed/Failed</c>、<c>Meshed→Stale</c>、
/// 任一态 <c>Evict→Absent</c>、<c>Failed/Stale</c> 可再请求/重建。
/// <para>父/子唯一覆盖：父 <see cref="ResidencyPhase.Meshed"/> 时子必须
/// <see cref="ResidencyPhase.Absent"/>（同一区域只画一套）。</para>
/// <para><b>未命中不是静默</b>：<see cref="TryNext"/> 显式返回 <see langword="false"/>；
/// <see cref="Apply"/> 必须带账，未命中计入 <see cref="ResidencyTransitionLedger"/>，
/// 连续达阈值即降级为 <see cref="ResidencyPhase.Failed"/> 并置 <c>Escalated</c>。</para>
/// </summary>
public static class ResidencyMachine
{
    /// <summary>
    /// 查表转移：<paramref name="next"/> 等于入参态 ⇔ 该组合未登记（表内每条转移都改变态）。
    /// <para>返回值即「是否命中」，调用方无法把未命中当成正常推进。</para>
    /// </summary>
    public static bool TryNext(ResidencyPhase phase, ResidencyEvent trigger, out ResidencyPhase next)
    {
        EnsureDefined(phase, trigger);

        next = (phase, trigger) switch
        {
            (ResidencyPhase.Absent, ResidencyEvent.Request) => ResidencyPhase.Requested,

            (ResidencyPhase.Requested, ResidencyEvent.BuildSucceeded) => ResidencyPhase.Meshed,
            (ResidencyPhase.Requested, ResidencyEvent.BuildFailed) => ResidencyPhase.Failed,
            (ResidencyPhase.Requested, ResidencyEvent.Evict) => ResidencyPhase.Absent,

            (ResidencyPhase.Meshed, ResidencyEvent.LevelChanged) => ResidencyPhase.Stale,
            (ResidencyPhase.Meshed, ResidencyEvent.Evict) => ResidencyPhase.Absent,

            (ResidencyPhase.Failed, ResidencyEvent.Request) => ResidencyPhase.Requested,
            (ResidencyPhase.Failed, ResidencyEvent.Evict) => ResidencyPhase.Absent,

            (ResidencyPhase.Stale, ResidencyEvent.BuildSucceeded) => ResidencyPhase.Meshed,
            (ResidencyPhase.Stale, ResidencyEvent.BuildFailed) => ResidencyPhase.Failed,
            (ResidencyPhase.Stale, ResidencyEvent.Evict) => ResidencyPhase.Absent,

            _ => phase,
        };

        return next != phase;
    }

    /// <summary>
    /// 推进一个记录并记账：命中 ⇒ 按表转移、连续未命中清零；
    /// 未命中 ⇒ 保持原态（<c>Absent</c>/<c>Failed</c>）或升级降级为 <c>Failed</c>，并让账本可见。
    /// </summary>
    public static ResidencyTransition Apply(
        in ResidencyEntry entry, ResidencyEvent trigger, ResidencyTransitionLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);

        if (TryNext(entry.Phase, trigger, out var next))
        {
            ledger.RecordMatched(entry.Identity.Address);
            return new ResidencyTransition(new ResidencyEntry(entry.Identity, next), Matched: true, Escalated: false);
        }

        bool escalated = ledger.RecordUnknown(entry.Identity.Address);
        var phase = escalated && entry.Phase is not (ResidencyPhase.Absent or ResidencyPhase.Failed)
            ? ResidencyPhase.Failed
            : entry.Phase;
        return new ResidencyTransition(new ResidencyEntry(entry.Identity, phase), Matched: false, Escalated: escalated);
    }

    /// <summary>
    /// 父子一致性：父 <c>Meshed</c> 时子必须 <c>Absent</c>。
    /// <para>入参须构成父子关系（父更粗且覆盖子），否则抛 —— 判据服务「同一区域只画一套」，
    /// 对非父子对给真值会把判据变成空转。</para>
    /// </summary>
    public static bool IsConsistent(in ResidencyEntry parent, in ResidencyEntry child)
    {
        if (parent.Identity.Address.Level <= child.Identity.Address.Level)
            throw new ArgumentException("parent 必须比 child 更粗（Level 更小）", nameof(parent));
        if (!parent.Identity.Address.Contains(child.Identity.Address))
            throw new ArgumentException("child 必须落在 parent 覆盖范围内", nameof(child));

        return !(parent.Phase == ResidencyPhase.Meshed && child.Phase != ResidencyPhase.Absent);
    }

    /// <summary>
    /// S3 守恒：<c>Resident = Meshed + Requested + Failed</c>。
    /// <para><see cref="ResidencyPhase.Stale"/> 不计入驻留（其网格已失效，等价于待重建的缺口，
    /// 计数留在可见化面而不是驻留账上）。</para>
    /// </summary>
    public static int ResidentCount(ReadOnlySpan<ResidencyEntry> entries)
    {
        int resident = 0;
        foreach (ref readonly var entry in entries)
        {
            if (entry.Phase is ResidencyPhase.Meshed or ResidencyPhase.Requested or ResidencyPhase.Failed)
                resident++;
        }

        return resident;
    }

    private static void EnsureDefined(ResidencyPhase phase, ResidencyEvent trigger)
    {
        if (!Enum.IsDefined(phase))
            throw new ArgumentOutOfRangeException(nameof(phase), phase, "未登记的驻留态");
        if (!Enum.IsDefined(trigger))
            throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "未登记的驻留事件");
    }
}

