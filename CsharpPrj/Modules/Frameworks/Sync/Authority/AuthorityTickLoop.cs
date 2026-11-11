using System.Diagnostics;
using Modules.Sync.Contracts;

namespace Modules.Sync.Authority;

/// <summary>
/// 权威端 10Hz 决策循环（由 20Hz 模拟 tick 驱动）：推进 Sync / ATB / 4×PP，按固定顺序对 3 条协议规则做短路求值，
/// 结算敌前摇与保护，并产出 12 字段可见投影。
/// <para>
/// <b>一个决策 tick 的内部顺序（写死，不可换序）：</b>
/// <list type="number">
/// <item>应用本 tick 的接管输入（确定性排序，见 <see cref="SubmitGuard"/>）；</item>
/// <item>Sync 基础恢复 <c>r</c>（钳制到 <c>[0, S_max]</c>）；</item>
/// <item>ATB 充能（钳制到 <c>[0, AtbScale]</c>）；</item>
/// <item>PP 被动回复（按固定周期，逐槽钳制）；</item>
/// <item>计算本 tick 的可见前摇线索；</item>
/// <item>3 条规则自上而下短路求值（命中即停，最多 3 条）；</item>
/// <item>敌方伤害结算与保护裁决（猜中免伤 + 回补，猜错在窗口关闭后进硬直）；</item>
/// <item>保护窗口过期 → 猜错硬直；</item>
/// <item>观测上报（<c>OnTickEvaluated</c>）。</item>
/// </list>
/// 快照不在这九步里：由宿主在 tick 末调用 <see cref="BuildSnapshot"/>（同 tick 恰好一条）。
/// 九步本身是 <see cref="AuthoritySteps"/> 的静态步函数（输入输出只经参数），本类只保留状态、顺序调用与观测上报。
/// </para>
/// <para>
/// <b>权威唯一裁决：</b>状态只由 <see cref="AdvanceSimTick"/> 推进；所有查询方法均不改状态，本类不做任何预测/回滚/插值
/// （预测属于客户端，MVP 里客户端也不做）。本类非线程安全，只允许由单一时钟线程驱动。
/// </para>
/// <para>
/// 契约依赖：消息类型、投影结构、哈希函数、指标 id 全部取自 <c>Modules.Sync.Contracts</c>；
/// 本目录只填 <see cref="SyncStateProjection"/> 的 12 个字段并用 <see cref="StateHash.Compute"/> 生成哈希，
/// 不新增字段、不自建快照类型、不另写哈希/编码。
/// </para>
/// </summary>
public sealed class AuthorityTickLoop : IAuthorityDiagnostics
{
    private readonly AuthorityTickClock _clock;
    private readonly SyncObserver _observer;
    private AuthorityState _state;
    private TickScratch _scratch;
    private bool _started;

    /// <summary>构造决策循环。</summary>
    /// <param name="clock">tick 时钟（频率由宿主从契约注入）。</param>
    /// <param name="hpMax">血量上限（契约 <c>SnapshotHpScale</c>，宿主注入）。</param>
    /// <param name="atbMax">行动条上限（契约 <c>AtbScale</c>，宿主注入）。</param>
    /// <param name="skillSlots">技能槽数（契约 <c>SkillSlots</c>，宿主注入）。</param>
    /// <param name="ppPerSlotMax">单槽 PP 上限（provisional 数值由宿主从 <see cref="MvpTuning"/> 取）。</param>
    /// <param name="ruleLimit">本局生效的规则条数（1..<see cref="SyncProtocol.MaxRules"/>，供 ruleCount sweep；求值永远从槽 0 起）。</param>
    /// <param name="observer">观测端口；null 时用 <see cref="NoopSyncObserver"/>。求值耗时由集成层在 tick 外层计时，不在此打点。</param>
    public AuthorityTickLoop(
        AuthorityTickClock clock,
        int hpMax,
        int atbMax,
        int skillSlots,
        int ppPerSlotMax,
        int ruleLimit,
        SyncObserver? observer = null)
    {
        if (clock is null)
        {
            throw new ArgumentNullException(nameof(clock));
        }

        if (hpMax <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hpMax), hpMax, "血量上限必须为正。");
        }

        if (ruleLimit <= 0 || ruleLimit > RuleTable.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(ruleLimit), ruleLimit, "生效规则条数必须落在 1..规则表容量。");
        }

        _clock = clock;
        _state = new AuthorityState(
            hpMax,
            atbMax,
            skillSlots,
            ppPerSlotMax,
            ruleLimit,
            new EnemyTelegraphScript(MvpTuning.EnemyAttackIntervalTicks, MvpTuning.EnemyWindupTicks));
        _scratch = TickScratch.Create();
        _observer = observer ?? new NoopSyncObserver();
    }

    /// <summary>tick 时钟（可读，不提供推进入口，推进只经本类的 <see cref="AdvanceSimTick"/>）。</summary>
    public AuthorityTickClock Clock => _clock;

    /// <summary>
    /// 逐步耗时回调：步下标 0..8 与耗时（<see cref="Stopwatch.Frequency"/> 分之一秒）。
    /// <para>只读观测：计时值不进入 <see cref="SyncStateProjection"/>，也不参与 <see cref="StateHash.Compute"/>；
    /// null 时不回调、不分配，但仍保留同一份九步调用顺序。</para>
    /// </summary>
    public Action<int, long>? StepTimed { get; set; }

    /// <summary>当前决策 tick。</summary>
    public long DecisionTick => _clock.DecisionTick;

    /// <summary>当前血量（千分制）。</summary>
    public int Hp => _state.Hp;

    /// <summary>血量上限。</summary>
    public int HpMax => _state.HpMax;

    /// <summary>撤离点是否激活（脚本设置；投影字段的来源）。</summary>
    public bool ExtractActive => _state.ExtractActive;

    /// <summary>最近一个决策 tick 求值到的可见前摇线索。</summary>
    public TelegraphCue Telegraph => _state.Telegraph;

    /// <summary>最近一个决策 tick 短路后实际求值的规则条数（<see cref="SyncObserver.OnTickEvaluated"/> 的入参）。</summary>
    public int LastEvaluatedRuleCount => _state.LastEvaluatedRuleCount;

    /// <summary>投影对外可见的 <c>GuardUntilTick</c>：0 = 无窗口。</summary>
    public long VisibleGuardUntilTick => _state.Guard.VisibleUntilTick;

    /// <summary>
    /// 应用剧本级初始化（撤离点标志、初始血量）：<b>只允许在第一个决策 tick 之前调用一次</b>。
    /// <para>tick 已开始后再调用直接抛 <see cref="InvalidOperationException"/>——把“tick 内不可写”从口头约定变成执行期约束。</para>
    /// </summary>
    public void ApplySetup(in AuthoritySetup setup)
    {
        if (_started)
        {
            throw new InvalidOperationException("setup 只允许在第一个决策 tick 之前应用。");
        }

        _state.ExtractActive = setup.ExtractActive;
        if (setup.Hp is { } hp)
        {
            _state.Hp = hp < 0 ? 0 : (hp > _state.HpMax ? _state.HpMax : hp);
        }
    }

    /// <summary>只读诊断快照（伤害计数与手动保护扣费结果；不参与协议判据）。</summary>
    public AuthorityDiagnostics BuildDiagnostics()
    {
        return new AuthorityDiagnostics(
            _state.DamageAvoidedCount,
            _state.DamageTakenCount,
            _state.ManualGuardOutcome,
            _state.LastMatchedRule,
            _state.LastAction,
            _state.StunUntilTick,
            _state.RetreatUntilTick);
    }

    /// <summary>
    /// 提交一次手动「预判保护」，在第 <paramref name="targetTick"/> 个决策 tick 生效（窗口按契约 0.5s = 5 tick）。
    /// <para>本调用只入队，真正的应用顺序与是否被接受由决策循环在目标 tick 裁决；权威端不做任何预测。</para>
    /// </summary>
    public void SubmitGuard(long targetTick)
    {
        Enqueue(targetTick, TakeoverRank.Guard, -1);
    }

    /// <summary>
    /// 提交一次手动「超频」：在第 <paramref name="targetTick"/> 个决策 tick 提前释放技能。
    /// <para>
    /// 契约的 <see cref="TakeoverCommand"/> 不带槽位，因此槽位在应用时由权威端<b>确定性裁决</b>：
    /// 取“PP 足够付额外消耗”的最小槽号（与规则 3 的最小可用槽口径一致）。
    /// </para>
    /// </summary>
    public void SubmitOvercharge(long targetTick)
    {
        Enqueue(targetTick, TakeoverRank.Overcharge, -1);
    }

    /// <summary>
    /// 推进一个模拟 tick；跨越决策边界时执行一次完整决策推进。返回 true 表示本次推进执行了决策 tick。
    /// </summary>
    public bool AdvanceSimTick()
    {
        if (!_clock.AdvanceSimTick())
        {
            return false;
        }

        StepDecision();
        return true;
    }

    /// <summary>
    /// 生成当前决策 tick 的 12 字段可见投影（字段顺序与命名严格取自契约，不增字段）。
    /// </summary>
    public SyncStateProjection BuildProjection()
    {
        return new SyncStateProjection
        {
            Tick = _clock.DecisionTick,
            Sync = _state.Budget.Value,
            Smax = _state.Budget.Max,
            Hp = _state.Hp,
            AtB = _state.Atb.Value,
            Pp0 = PpOrZero(0),
            Pp1 = PpOrZero(1),
            Pp2 = PpOrZero(2),
            Pp3 = PpOrZero(3),
            GuardUntilTick = _state.Guard.VisibleUntilTick,
            Telegraph = (byte)_state.Telegraph,
            ExtractActive = _state.ExtractActive,
        };
    }

    /// <summary>
    /// 生成当前决策 tick 的完整快照：投影 + 投影的规范化哈希。
    /// <para>哈希含 <c>Tick</c>，因此同一状态不同 tick 的哈希必然不同（R6 口径）。</para>
    /// </summary>
    public Snapshot BuildSnapshot()
    {
        var projection = BuildProjection();
        return new Snapshot
        {
            Tick = projection.Tick,
            Projection = projection,
            StateHash = StateHash.Compute(projection),
        };
    }

    // ---------------------------------------------------------------- 决策推进

    /// <summary>
    /// 一拍 = 九步固定顺序（协议契约）。顺序只写在这里一处；<see cref="AuthoritySteps"/> 只提供同签名的静态步函数。
    /// </summary>
    private void StepDecision()
    {
        _started = true;
        var input = new TickInputs(_clock.DecisionTick);
        Action<int, long>? timed = StepTimed;

        // 计时只读包裹：九步调用顺序仍是唯一一份，计时值不回写状态、不参与哈希。
        long mark = Stopwatch.GetTimestamp();
        AuthoritySteps.ApplyTakeovers(in input, ref _state, ref _scratch);
        mark = Mark(0, mark, timed);
        AuthoritySteps.RegenerateSync(in input, ref _state);
        mark = Mark(1, mark, timed);
        AuthoritySteps.ChargeAtb(in input, ref _state);
        mark = Mark(2, mark, timed);
        AuthoritySteps.RegeneratePp(in input, ref _state);
        mark = Mark(3, mark, timed);
        AuthoritySteps.ComputeTelegraph(in input, ref _state);
        mark = Mark(4, mark, timed);
        AuthoritySteps.EvaluateRules(in input, ref _state);
        mark = Mark(5, mark, timed);
        AuthoritySteps.ResolveEnemyAttack(in input, ref _state);
        mark = Mark(6, mark, timed);
        AuthoritySteps.ExpireGuard(in input, ref _state);
        mark = Mark(7, mark, timed);
        AuthoritySteps.ReportEvaluation(in input, in _state, _observer);
        Mark(8, mark, timed);
    }

    private static long Mark(int step, long since, Action<int, long>? sink)
    {
        long now = Stopwatch.GetTimestamp();
        sink?.Invoke(step, now - since);
        return now;
    }

    // ---------------------------------------------------------------- 接管输入

    private void Enqueue(long targetTick, TakeoverRank rank, int slot)
    {
        if (targetTick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetTick), targetTick, "目标 tick 不得为负。");
        }

        _scratch.Pending.Add(new PendingTakeover
        {
            TargetTick = targetTick,
            Sequence = _scratch.NextSequence++,
            Rank = rank,
            Slot = slot,
        });
    }

    private int PpOrZero(int slot)
    {
        return slot < _state.Skills.SlotCount ? _state.Skills[slot] : 0;
    }
}
