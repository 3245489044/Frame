using BasicMethod.Initialization.Errors;
using ContractFramework.Abstractions;
using ContractFramework.Runtime;

namespace Share.TaskStatusPool.Loops;

/// <summary>
/// 判据 → 失败账本的唯一映射（装配侧）：把 <see cref="JudgmentHub"/> 的裁决落成熔断等级与 halt。
/// <para>为什么必须有：此前 15s/30s 观测、UI 上界放弃等都只报告不裁决，「观测」与「入账」之间没有口；
/// 本类是该口的唯一实现，领域语义（fatal/halt）留在这里，框架只负责分发。</para>
/// <para>映射与 <see cref="ContractVerdictLogic.Conjunction"/> 同真值域：T ⇒ 不记账；
/// F（有证据的违例）与 ⊥（不可判定，fail-closed）⇒ <see cref="IFailureBudget.Apply"/>(Fatal)；
/// NotApplicable 不参与（与「放行只认 Applicable ∧ True」一致）。</para>
/// </summary>
public sealed class FailureBudgetJudgmentSink : IJudgmentSink
{
    private readonly FailureBudget _budget;
    private readonly ControlFlag _flag;

    /// <param name="budget">失败账本（唯一等级来源）。</param>
    /// <param name="flag">控制位（level=3 时置 halt）。</param>
    public FailureBudgetJudgmentSink(FailureBudget budget, ControlFlag flag)
    {
        _budget = budget ?? throw new ArgumentNullException(nameof(budget));
        _flag = flag ?? throw new ArgumentNullException(nameof(flag));
    }

    /// <summary>接收一条判据并按上面的映射入账；到 level=3 置 halt（Trip 语义只在 <see cref="FailureBudget"/> 内）。</summary>
    public void Publish(JudgmentFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (fact.Applicability == JudgmentApplicability.NotApplicable) return;
        if (fact.Verdict == ContractVerdict.True) return;

        _budget.Apply(ErrorTolerance.Fatal);
        if (_budget.IsTripped && !_flag.Halt) _flag.SetHalt();
    }
}
