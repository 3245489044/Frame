using Modules.Sync.Contracts;

namespace Modules.Sync.Authority;

/// <summary>
/// 一个决策 tick 的 9 个步函数：<b>只经参数读写状态</b>，不触碰外层类字段。
/// <para>
/// 调用顺序仍写死在 <see cref="AuthorityTickLoop.StepDecision"/> 一处——顺序、钳制与取整是协议契约的一部分，
/// 不做数据驱动的“可配置顺序”（否则会出现第二个顺序真相源）。
/// </para>
/// </summary>
internal static class AuthoritySteps
{
    /// <summary>步骤 1：应用本 tick 的接管输入（确定性排序 + 预算裁决 + 迟到丢弃）。</summary>
    public static void ApplyTakeovers(in TickInputs input, ref AuthorityState state, ref TickScratch scratch)
    {
        long tick = input.Tick;
        state.ManualGuardApplied = false;
        state.ManualGuardOutcome = ManualGuardOutcome.None;

        List<PendingTakeover> due = scratch.Due;
        due.Clear();
        for (int i = 0; i < scratch.Pending.Count; i++)
        {
            if (scratch.Pending[i].TargetTick == tick)
            {
                due.Add(scratch.Pending[i]);
            }
        }

        if (due.Count > 1)
        {
            due.Sort(ComparePending);
        }

        bool guardApplied = false;
        int overchargeMask = 0;

        for (int i = 0; i < due.Count; i++)
        {
            PendingTakeover item = due[i];
            if (item.Rank == TakeoverRank.Guard)
            {
                if (guardApplied)
                {
                    if (state.ManualGuardOutcome == ManualGuardOutcome.None)
                    {
                        state.ManualGuardOutcome = ManualGuardOutcome.RejectedDuplicate;
                    }

                    continue;
                }

                if (!state.Budget.TrySpend(MvpTuning.ManualGuardCost))
                {
                    if (state.ManualGuardOutcome == ManualGuardOutcome.None)
                    {
                        state.ManualGuardOutcome = ManualGuardOutcome.RejectedUnfunded;
                    }

                    continue;
                }

                state.Guard.Open(tick, SyncProtocol.GuardWindowTicks, penaltyOnMiss: true);
                state.ManualGuardApplied = true;
                state.ManualGuardOutcome = ManualGuardOutcome.Applied;
                guardApplied = true;
                continue;
            }

            // 超频：槽位由权威端确定性裁决（最小可用槽），契约命令里不带槽位
            int slot = FirstSlotWithPp(state, MvpTuning.OverchargeExtraPp);
            if (slot < 0)
            {
                continue;
            }

            int bit = 1 << slot;
            if ((overchargeMask & bit) != 0)
            {
                continue;
            }

            if (!state.Budget.CanSpend(MvpTuning.ManualOverchargeCost))
            {
                continue;
            }

            state.Budget.TrySpend(MvpTuning.ManualOverchargeCost);
            state.Skills.TryConsume(slot, MvpTuning.OverchargeExtraPp);
            state.Atb.Clear();
            overchargeMask |= bit;
        }

        // 目标 tick 已过且尚未应用：按“迟到”丢弃（计数归会话/契约侧，权威侧不新增指标）。
        for (int i = scratch.Pending.Count - 1; i >= 0; i--)
        {
            if (scratch.Pending[i].TargetTick < tick)
            {
                if (scratch.Pending[i].Rank == TakeoverRank.Guard
                    && state.ManualGuardOutcome == ManualGuardOutcome.None)
                {
                    state.ManualGuardOutcome = ManualGuardOutcome.RejectedLate;
                }

                scratch.Pending.RemoveAt(i);
            }
        }
    }

    /// <summary>步骤 2：Sync 基础恢复（钳制到 [0, S_max]）。</summary>
    public static void RegenerateSync(in TickInputs input, ref AuthorityState state)
    {
        state.Budget.Regenerate(MvpTuning.SyncRegenPerDecisionTick);
    }

    /// <summary>步骤 3：ATB 充能（钳制到 [0, AtbScale]；硬直只封协议动作，不封充能）。</summary>
    public static void ChargeAtb(in TickInputs input, ref AuthorityState state)
    {
        state.Atb.Charge(MvpTuning.AtbChargePerDecisionTick);
    }

    /// <summary>步骤 4：PP 被动回复（按固定周期，逐槽钳制；无回复的 tick 不改状态）。</summary>
    public static void RegeneratePp(in TickInputs input, ref AuthorityState state)
    {
        if (input.Tick > 0 && input.Tick % MvpTuning.PpRegenIntervalTicks == 0)
        {
            state.Skills.RegenerateAll(MvpTuning.PpRegenPerSlot);
        }
    }

    /// <summary>步骤 5：计算本 tick 的可见前摇线索。</summary>
    public static void ComputeTelegraph(in TickInputs input, ref AuthorityState state)
    {
        state.Telegraph = state.Enemy.CueAt(input.Tick);
    }

    /// <summary>
    /// 步骤 6：短路求值，从槽 0 起最多 <c>min(ruleLimit, 3)</c> 条；第一条条件为真者执行动作并立即返回。
    /// 硬直期间整轮不求值（硬直是保护猜错的代价，MVP 用“不执行动作”表达）。
    /// </summary>
    public static void EvaluateRules(in TickInputs input, ref AuthorityState state)
    {
        long tick = input.Tick;

        state.LastMatchedRule = null;
        state.LastAction = RuleAction.None;
        state.LastEvaluatedRuleCount = 0;

        if (IsStunned(state, tick))
        {
            return;
        }

        int limit = state.RuleLimit < RuleTable.Count ? state.RuleLimit : RuleTable.Count;
        for (int i = 0; i < limit; i++)
        {
            RuleEntry rule = RuleTable.At(i);
            state.LastEvaluatedRuleCount++;
            if (!ConditionHolds(rule, state, tick))
            {
                continue;
            }

            ExecuteAction(rule, ref state, tick);
            state.LastMatchedRule = rule.Id;
            state.LastAction = rule.Action;
            return; // 短路：后面的槽不再求值
        }
    }

    /// <summary>步骤 7：敌方伤害结算与保护裁决（猜中免伤 + 回补，猜错在窗口关闭后进硬直）。</summary>
    public static void ResolveEnemyAttack(in TickInputs input, ref AuthorityState state)
    {
        long tick = input.Tick;
        if (!state.Enemy.ResolvesAt(tick))
        {
            return;
        }

        if (state.Guard.Covers(tick))
        {
            state.Guard.Absorb();
            state.Budget.Refund(MvpTuning.GuardHitSyncRefund);
            state.DamageAvoidedCount++;
            return;
        }

        state.DamageTakenCount++;
        long hp = (long)state.Hp - MvpTuning.EnemyAttackDamage;
        state.Hp = hp < 0 ? 0 : (int)hp;
    }

    /// <summary>步骤 8：窗口过期 → 猜错硬直。</summary>
    public static void ExpireGuard(in TickInputs input, ref AuthorityState state)
    {
        long tick = input.Tick;
        if (!state.Guard.ExpiredAt(tick))
        {
            return;
        }

        if (state.Guard.CloseAndReportMiss())
        {
            // 硬直区间：[tick+1, tick+12] 共 12 个决策 tick（本 tick 的规则已在结算前求值）
            state.StunUntilTick = tick + MvpTuning.GuardMissStunTicks;
        }
    }

    /// <summary>步骤 9：观测上报（耗时由集成层在 tick 外层计时，不在此打点）。</summary>
    public static void ReportEvaluation(in TickInputs input, in AuthorityState state, SyncObserver observer)
    {
        observer.OnTickEvaluated(input.Tick, state.LastEvaluatedRuleCount);
    }

    /// <summary>同 tick 内的确定性应用顺序：提交序号 → 槽类型 → 槽位。</summary>
    private static int ComparePending(PendingTakeover left, PendingTakeover right)
    {
        if (left.Sequence != right.Sequence)
        {
            return left.Sequence < right.Sequence ? -1 : 1;
        }

        if (left.Rank != right.Rank)
        {
            return left.Rank < right.Rank ? -1 : 1;
        }

        if (left.Slot != right.Slot)
        {
            return left.Slot < right.Slot ? -1 : 1;
        }

        return 0;
    }

    private static bool ConditionHolds(in RuleEntry rule, in AuthorityState state, long tick)
    {
        switch (rule.Id)
        {
            case RuleId.TelegraphGuard:
                // 前摇可见 + 当前无窗口（避免同一段前摇重复扣预算）+ 付得起 c₁
                return state.Telegraph != TelegraphCue.None
                    && !state.Guard.IsOpen
                    && state.Budget.CanSpend(rule.Cost);

            case RuleId.LowHpRetreat:
                // 血量阈值 + 撤离激活 + 不在后撤保持中 + 付得起 c₂
                return state.Hp <= MvpTuning.RetreatHpThreshold
                    && state.ExtractActive
                    && !IsRetreating(state, tick)
                    && state.Budget.CanSpend(rule.Cost);

            case RuleId.AtbSkill:
                // ATB 满 + 还有 PP + 不在后撤保持中 + 付得起 c₃
                return state.Atb.IsFull
                    && state.Skills.Total > 0
                    && !IsRetreating(state, tick)
                    && state.Budget.CanSpend(rule.Cost);

            default:
                return false;
        }
    }

    private static void ExecuteAction(in RuleEntry rule, ref AuthorityState state, long tick)
    {
        switch (rule.Action)
        {
            case RuleAction.Guard:
                // 条件已保证余额足够；自动保护猜错不罚硬直（MVP 不做“被骗长冷却”）
                state.Budget.TrySpend(rule.Cost);
                state.Guard.Open(tick, SyncProtocol.GuardWindowTicks, penaltyOnMiss: false);
                break;

            case RuleAction.Retreat:
                state.Budget.TrySpend(rule.Cost);
                state.RetreatUntilTick = tick + MvpTuning.RetreatHoldTicks - 1;
                break;

            case RuleAction.Skill:
                int slot = FirstSlotWithPp(state, 1);
                if (slot < 0)
                {
                    return; // 条件已保证 Total > 0，此处不可达
                }

                state.Budget.TrySpend(rule.Cost);
                state.Skills.TryConsume(slot, 1);
                state.Atb.Clear();
                break;
        }
    }

    private static int FirstSlotWithPp(in AuthorityState state, int requiredPp)
    {
        for (int slot = 0; slot < state.Skills.SlotCount; slot++)
        {
            if (state.Skills.CanConsume(slot, requiredPp))
            {
                return slot;
            }
        }

        return -1;
    }

    private static bool IsStunned(in AuthorityState state, long tick)
    {
        return state.StunUntilTick != 0 && tick <= state.StunUntilTick;
    }

    private static bool IsRetreating(in AuthorityState state, long tick)
    {
        return state.RetreatUntilTick != 0 && tick <= state.RetreatUntilTick;
    }
}
