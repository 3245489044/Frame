using ContractFramework.Abstractions;

namespace ContractFramework.Runtime;

/// <summary>
/// 单条判据事实（运行期判据的**唯一出口形态**）：轴 + 主体 + 三值裁决 + 适用性 + 受控码 + 明细 + 计数。
/// <para>设计约束：</para>
/// <para>1. 放行只认 <c>Applicable ∧ Verdict=True</c>（<c>⊥</c> 恒 fail-closed，<c>NotApplicable</c> 不自动放行）。</para>
/// <para>2. <c>Fail</c>/<c>Pending</c> 必须带非空 <see cref="JudgmentCode"/>（禁「只有结论、没有原因」）。</para>
/// <para>3. 合成沿用 <see cref="ContractVerdictLogic.Conjunction"/>（<c>⊥</c> 吸收 <c>F</c> 吸收 <c>T</c>），不另造真值域。</para>
/// </summary>
public sealed record JudgmentFact(
    string Axis,
    string Subject,
    ContractVerdict Verdict,
    JudgmentApplicability Applicability,
    JudgmentCode Code,
    string Detail,
    JudgmentCounts Counts)
{
    /// <summary>是否放行（仅「适用 ∧ T」）。</summary>
    public bool Released => Applicability == JudgmentApplicability.Applicable && Verdict == ContractVerdict.True;

    /// <summary>是否阻断（含 <c>⊥</c> 与不适用）。</summary>
    public bool Blocked => !Released;

    /// <summary>通过。</summary>
    public static JudgmentFact Pass(string axis, string subject, JudgmentCounts? counts = null, string detail = "")
        => new(axis, subject, ContractVerdict.True, JudgmentApplicability.Applicable,
            JudgmentCode.Parse("ok"), detail ?? string.Empty, counts ?? JudgmentCounts.Empty);

    /// <summary>违例（有结构事实证据）。</summary>
    public static JudgmentFact Fail(string axis, string subject, string code, string detail, JudgmentCounts? counts = null)
    {
        var parsed = JudgmentCode.Parse(code);
        if (parsed.IsEmpty)
        {
            throw new ArgumentException("[judgment] Fail 必须带非空受控原因码（空码 = 判据不可判定）", nameof(code));
        }

        return new JudgmentFact(axis, subject, ContractVerdict.False, JudgmentApplicability.Applicable,
            parsed, detail ?? string.Empty, counts ?? JudgmentCounts.Empty);
    }

    /// <summary>不可判定/未就绪（<c>⊥</c>，fail-closed）。</summary>
    public static JudgmentFact Pending(string axis, string subject, string code, string detail, JudgmentCounts? counts = null)
    {
        var parsed = JudgmentCode.Parse(code);
        if (parsed.IsEmpty)
        {
            throw new ArgumentException("[judgment] Pending 必须带非空受控原因码（空码 = 判据不可判定）", nameof(code));
        }

        return new JudgmentFact(axis, subject, ContractVerdict.Bottom, JudgmentApplicability.Applicable,
            parsed, detail ?? string.Empty, counts ?? JudgmentCounts.Empty);
    }

    /// <summary>不适用（不参与合取；是否放行由调用方显式决定）。</summary>
    public static JudgmentFact NotApplicable(string axis, string subject, string code = "not-applicable", string detail = "")
        => new(axis, subject, ContractVerdict.True, JudgmentApplicability.NotApplicable,
            JudgmentCode.Parse(code), detail ?? string.Empty, JudgmentCounts.Empty);

    /// <summary>
    /// 合取合成（同一主体上的多条判据）。
    /// <para>空入参 ⇒ <c>⊥</c>（无判据 = 未知，不作放行依据；与 <c>CriterionRegistry.Evaluate</c> 空判据同一定义）；
    /// 全为不适用 ⇒ <c>NotApplicable</c>（有判据且结构上不成立）；否则逐条合取，
    /// 码取首个与聚合裁决同档的非空码，计数按「后到覆盖」合并。</para>
    /// </summary>
    public static JudgmentFact Combine(string axis, string subject, params JudgmentFact[] facts)
    {
        var list = facts is null ? Array.Empty<JudgmentFact>() : facts.Where(fact => fact is not null).ToArray();
        if (list.Length == 0)
        {
            // 权威: «axioms:AX-FRAME.CriterionWellFormedness»（¬wellformed → ⊥）· «axioms:AX.NoSilentOutlet»
            return Pending(axis, subject, "empty", "没有可合成的判据");
        }

        var applicable = list.Where(fact => fact.Applicability == JudgmentApplicability.Applicable).ToArray();
        if (applicable.Length == 0)
        {
            var first = list[0];
            return NotApplicable(axis, subject, first.Code.IsEmpty ? "not-applicable" : first.Code.Value, first.Detail);
        }

        var verdict = applicable.Aggregate(
            ContractVerdict.True,
            (current, fact) => ContractVerdictLogic.Conjunction(current, fact.Verdict));

        var code = FirstCodeOfTier(applicable, verdict);
        var detail = string.Join(
            "; ",
            applicable.Select(fact => fact.Detail)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.Ordinal));
        var counts = applicable.Aggregate(JudgmentCounts.Empty, (current, fact) => current.Merge(fact.Counts));

        return new JudgmentFact(axis, subject, verdict, JudgmentApplicability.Applicable, code, detail, counts);
    }

    /// <summary>单行证据（日志/断言文案最小信息量）。</summary>
    public string Describe()
        => $"{Axis}[{Subject}] verdict={Verdict} applicable={Applicability} code={Code} counts={Counts.Describe()}"
           + (string.IsNullOrWhiteSpace(Detail) ? string.Empty : " detail=" + Detail);

    private static JudgmentCode FirstCodeOfTier(IEnumerable<JudgmentFact> facts, ContractVerdict verdict)
    {
        var tier = verdict == ContractVerdict.Bottom ? ContractVerdict.Bottom : ContractVerdict.False;
        foreach (var fact in facts)
        {
            if (fact.Verdict == tier && !fact.Code.IsEmpty) return fact.Code;
        }

        return JudgmentCode.Parse("ok");
    }
}
