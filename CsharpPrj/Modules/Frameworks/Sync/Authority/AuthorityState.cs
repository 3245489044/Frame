using Modules.Sync.Contracts;

namespace Modules.Sync.Authority;

/// <summary>
/// 权威端一拍所需的全部可变状态：<b>只装状态，不含算法</b>。
/// <para>
/// 四个资源 owner（<see cref="Budget"/> / <see cref="Atb"/> / <see cref="Skills"/> / <see cref="Guard"/>）
/// 只在 <see cref="AuthoritySteps"/> 的步函数内经各自的意图方法写入；对外不整对象外泄。
/// </para>
/// <para>常量字段（<see cref="HpMax"/> / <see cref="RuleLimit"/> / <see cref="Enemy"/>）随状态一次性构造，不参与 tick 内写入。</para>
/// </summary>
internal sealed class AuthorityState
{
    public AuthorityState(
        int hpMax,
        int atbMax,
        int skillSlots,
        int ppPerSlotMax,
        int ruleLimit,
        EnemyTelegraphScript enemy)
    {
        Budget = new SyncBudget(MvpTuning.SyncMax);
        Atb = new AtbTrack(atbMax);
        Skills = new PpTrack(skillSlots, ppPerSlotMax);
        Guard = new GuardWindow();
        Enemy = enemy;
        HpMax = hpMax;
        Hp = hpMax;
        RuleLimit = ruleLimit;
    }

    /// <summary>同步预算 owner。</summary>
    public SyncBudget Budget { get; }

    /// <summary>行动条 owner。</summary>
    public AtbTrack Atb { get; }

    /// <summary>四技能 PP owner。</summary>
    public PpTrack Skills { get; }

    /// <summary>保护窗口 owner。</summary>
    public GuardWindow Guard { get; }

    /// <summary>脚本化敌人节拍（只读查表，无状态）。</summary>
    public EnemyTelegraphScript Enemy { get; }

    /// <summary>血量上限（千分制）。</summary>
    public int HpMax { get; }

    /// <summary>本局生效的规则条数（1..<see cref="RuleTable.Count"/>）。</summary>
    public int RuleLimit { get; }

    /// <summary>当前血量（千分制）。</summary>
    public int Hp { get; set; }

    /// <summary>撤离点是否激活（规则 2 的条件输入）。</summary>
    public bool ExtractActive { get; set; }

    /// <summary>硬直结束 tick（含）；0 = 无硬直。</summary>
    public long StunUntilTick { get; set; }

    /// <summary>后撤保持结束 tick（含）；0 = 未后撤。</summary>
    public long RetreatUntilTick { get; set; }

    /// <summary>本 tick 的可见前摇线索。</summary>
    public TelegraphCue Telegraph { get; set; } = TelegraphCue.None;

    /// <summary>本 tick 命中的规则槽；未命中为 null。</summary>
    public RuleId? LastMatchedRule { get; set; }

    /// <summary>本 tick 执行的动作。</summary>
    public RuleAction LastAction { get; set; }

    /// <summary>本 tick 短路后实际求值的规则条数。</summary>
    public int LastEvaluatedRuleCount { get; set; }

    /// <summary>保护免伤次数（剧本与摘要用，不是指标 id）。</summary>
    public int DamageAvoidedCount { get; set; }

    /// <summary>实际挨打次数（剧本与摘要用，不是指标 id）。</summary>
    public int DamageTakenCount { get; set; }

    /// <summary>本 tick 是否因手动保护实际扣费（诊断用，不参与协议判据）。</summary>
    public bool ManualGuardApplied { get; set; }

    /// <summary>本 tick 手动保护的裁决结果（诊断用，不参与协议判据）。</summary>
    public ManualGuardOutcome ManualGuardOutcome { get; set; }
}
