namespace WorkflowExecution.Iteration;

/// <summary>
/// 目标声明目录（设计 §7.5 / 附录 A <c>Config/workflows/goal/*.ushar</c> 的代码侧承载）。
/// <para>
/// 纪律：① 判据只取结构事实（<see cref="IterationGoalCriteria"/>）；② 组合只允许 AND；
/// ③ 声明缺失 ⇒ 不推断（<see cref="Default"/> 只是唯一内置样张，不是兜底）。
/// </para>
/// </summary>
public static class IterationGoalSpecCatalog
{
    /// <summary>内置样张：确定性代码更绰工作流（CCW）的终点判据。</summary>
    public static IterationGoalSpec Default { get; } = new(new[]
    {
        IterationGoalCriteria.CompileGreen,
        IterationGoalCriteria.TestGreen,
        IterationGoalCriteria.GateGreen,
        IterationGoalCriteria.ScopeContained,
        IterationGoalCriteria.FingerprintAligned,
        IterationGoalCriteria.FactPresent,
    });

    /// <summary>按名取声明（当前只有内置样张；新声明文件接入后在此登记一行）。</summary>
    public static bool TryGet(string name, out IterationGoalSpec spec)
    {
        if (string.Equals(name, "ccw", StringComparison.Ordinal))
        {
            spec = Default;
            return true;
        }

        spec = Default;
        return false;
    }

    /// <summary>全目录结构校验（空 = 合格）。</summary>
    public static IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        foreach (var issue in Default.Validate())
        {
            issues.Add(issue);
        }

        return issues;
    }
}
