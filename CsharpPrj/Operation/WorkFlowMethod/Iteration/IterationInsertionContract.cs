using WorkflowExecution.Pipeline;

namespace WorkflowExecution.Iteration;

/// <summary>插入种类受控词表（设计 §7.4 / §5.3：插入 = 阶段插入 + 步骤插入，不新造调度器）。</summary>
public static class IterationInsertionKinds
{
    /// <summary>在某阶段之前插入一段（浮点 Order 定位）。</summary>
    public const string StageBefore = "stage-before";

    /// <summary>在某阶段之后插入一段。</summary>
    public const string StageAfter = "stage-after";

    /// <summary>向 <c>ExecutionPlan.Steps</c> 追加一个步骤（plan.resolved 版本 +1）。</summary>
    public const string StepAppend = "step-append";

    /// <summary>封闭取值域。</summary>
    public static readonly IReadOnlyList<string> All = new[] { StageBefore, StageAfter, StepAppend };

    /// <summary>合法性判定。</summary>
    public static bool IsValid(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return false;
        }

        foreach (var value in All)
        {
            if (string.Equals(value, kind, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>插入守卫受控词表（<c>[Guard]</c> 复用的判据键；未登记即拒绝插入）。</summary>
public static class IterationInsertionGuards
{
    /// <summary>目标仍开放（未裁决）。</summary>
    public const string GoalOpen = "goal-open";

    /// <summary>预算仍有余额。</summary>
    public const string BudgetRemaining = "budget-remaining";

    /// <summary>频率档允许（variant / instance 才允许运行期插入）。</summary>
    public const string TierAllows = "tier-allows";

    /// <summary>无写面冲突（分区 + baseFingerprint 一致）。</summary>
    public const string NoConflict = "no-conflict";

    /// <summary>封闭取值域。</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        GoalOpen, BudgetRemaining, TierAllows, NoConflict,
    };

    /// <summary>合法性判定。</summary>
    public static bool IsValid(string? guard)
    {
        if (string.IsNullOrWhiteSpace(guard))
        {
            return false;
        }

        foreach (var value in All)
        {
            if (string.Equals(value, guard, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 一条插入声明（`Config/workflows/insertion/*.ushar` 的代码侧载体）：
/// <c>kind</c> + <c>target</c> + <c>guards</c>（全部满足方可插入）。
/// </summary>
/// <param name="Kind">插入种类（∈ <see cref="IterationInsertionKinds.All"/>）。</param>
/// <param name="Target">阶段名（stage-*）或 "ExecutionPlan"（step-append）。</param>
/// <param name="Guards">守卫键集（非空；仅 AND）。</param>
public sealed record IterationInsertionDeclaration(
    string Kind,
    string Target,
    IReadOnlyList<string> Guards)
{
    /// <summary>结构校验（空 = 合格）。</summary>
    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();

        if (!IterationInsertionKinds.IsValid(Kind))
        {
            issues.Add($"[N1] 插入种类非法：'{Kind}'（∈ {string.Join("|", IterationInsertionKinds.All)}）");
        }

        if (string.IsNullOrWhiteSpace(Target))
        {
            issues.Add("[N2] 插入目标为空");
        }
        else if (Kind == IterationInsertionKinds.StepAppend)
        {
            if (!string.Equals(Target, IterationContextKeys.ExecutionPlan, StringComparison.Ordinal))
            {
                issues.Add($"[N2] step-append 的目标必须是 '{IterationContextKeys.ExecutionPlan}'（实际 '{Target}'）");
            }
        }
        else if (IterationInsertionKinds.IsValid(Kind))
        {
            var known = false;
            foreach (var name in PipelineStageNames.AllStages)
            {
                if (string.Equals(name, Target, StringComparison.OrdinalIgnoreCase))
                {
                    known = true;
                    break;
                }
            }

            if (!known)
            {
                issues.Add($"[N2] 阶段插入目标未登记：'{Target}'（∈ {string.Join("|", PipelineStageNames.AllStages)}）");
            }
        }

        if (Guards is null || Guards.Count == 0)
        {
            issues.Add("[N3] 插入声明缺 guards（插入必须有守卫，禁无条件插入）");
            return issues;
        }

        foreach (var guard in Guards)
        {
            if (!IterationInsertionGuards.IsValid(guard))
            {
                issues.Add($"[N4] 守卫键非法：'{guard}'（∈ {string.Join("|", IterationInsertionGuards.All)}）");
            }
        }

        return issues;
    }
}
