namespace WorkflowExecution.Iteration;

/// <summary>
/// Goal 判据受控词表（设计 §7.5）：判据只取**结构事实**，<c>llm-self-eval</c> 不得作为判据。
/// </summary>
public static class IterationGoalCriteria
{
    /// <summary>编译通过。</summary>
    public const string CompileGreen = "compile-green";

    /// <summary>定向测试通过。</summary>
    public const string TestGreen = "test-green";

    /// <summary>定向门禁通过。</summary>
    public const string GateGreen = "gate-green";

    /// <summary>改动面在授权范围内。</summary>
    public const string ScopeContained = "scope-contained";

    /// <summary>源码指纹与产物指纹对齐。</summary>
    public const string FingerprintAligned = "fingerprint-aligned";

    /// <summary>事实存在（无静默缺项）。</summary>
    public const string FactPresent = "fact-present";

    /// <summary>封闭取值域。</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        CompileGreen, TestGreen, GateGreen, ScopeContained, FingerprintAligned, FactPresent,
    };

    /// <summary>明确禁止作为判据的取值（自评不是结构事实）。</summary>
    public static readonly IReadOnlyList<string> Forbidden = new[] { "llm-self-eval" };

    /// <summary>合法性判定（null / 未登记 / 禁用值 ⇒ false）。</summary>
    public static bool IsValid(string? criterion)
    {
        if (string.IsNullOrWhiteSpace(criterion))
        {
            return false;
        }

        foreach (var known in All)
        {
            if (string.Equals(known, criterion, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 目标声明：判据集合（**只允许 AND**，不允许 OR —— 设计 D6）。
/// </summary>
/// <param name="Criteria">判据集（非空、无重复、全部 ∈ <see cref="IterationGoalCriteria.All"/>）。</param>
public sealed record IterationGoalSpec(IReadOnlyList<string> Criteria)
{
    /// <summary>结构校验（空 = 合格）。</summary>
    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();

        if (Criteria is null || Criteria.Count == 0)
        {
            issues.Add("[G1] 目标判据为空（判据不可判 ⇒ ⊥）");
            return issues;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var criterion in Criteria)
        {
            if (!IterationGoalCriteria.IsValid(criterion))
            {
                issues.Add($"[G2] 目标判据非法：'{criterion}'（合法值: {string.Join(",", IterationGoalCriteria.All)}）");
                continue;
            }

            if (!seen.Add(criterion))
            {
                issues.Add($"[G3] 目标判据重复：'{criterion}'");
            }
        }

        return issues;
    }
}

/// <summary>
/// 目标裁决（三态显式，禁静默）：<see cref="Decidable"/>=false 表示存在未知事实，
/// 不得当作通过（NoSilentOutlet：Unknown ≠ Known(T)）。
/// </summary>
/// <param name="Decidable">全部判据均有已知事实（无 Unknown）。</param>
/// <param name="Satisfied">可判且全部判据为真。</param>
/// <param name="Unmet">未满足 / 事实缺失的判据（声明序）。</param>
public sealed record IterationGoalVerdict(
    bool Decidable,
    bool Satisfied,
    IReadOnlyList<string> Unmet);

/// <summary>目标裁决器（纯函数；不取数、不落盘）。</summary>
public static class IterationGoalEvaluator
{
    /// <summary>
    /// 求值：判据 ∧ 事实。<c>facts[criterion]=null</c> 或缺失 ⇒ Unknown（<see cref="IterationGoalVerdict.Decidable"/>=false）。
    /// </summary>
    public static IterationGoalVerdict Evaluate(
        IterationGoalSpec spec,
        IReadOnlyDictionary<string, bool?> facts)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(facts);

        var issues = spec.Validate();
        if (issues.Count > 0)
        {
            throw new InvalidOperationException($"目标声明不合格：{string.Join("；", issues)}");
        }

        var unmet = new List<string>();
        var decidable = true;

        foreach (var criterion in spec.Criteria)
        {
            if (!facts.TryGetValue(criterion, out var value) || value is null)
            {
                decidable = false;
                unmet.Add(criterion);
                continue;
            }

            if (value == false)
            {
                unmet.Add(criterion);
            }
        }

        return new IterationGoalVerdict(decidable, decidable && unmet.Count == 0, unmet);
    }
}
