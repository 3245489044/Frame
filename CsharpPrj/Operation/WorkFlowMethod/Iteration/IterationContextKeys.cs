namespace WorkflowExecution.Iteration;

/// <summary>
/// Iteration 上下文键（**唯一键表**）：阶段间只经 <see cref="TConfig.IExecutionContext"/> 的键交换引用，
/// 调用点禁各自拼串（防同一事实两种写法）。
/// </summary>
public static class IterationContextKeys
{
    /// <summary>执行计划键（**既有键，权威在 <c>CentralPipeline</c>**：不得改名）。</summary>
    public const string ExecutionPlan = "ExecutionPlan";

    /// <summary>阶段结果聚合键（<c>PipelineSession</c> 写入）。</summary>
    public const string StageResults = "stage.results";

    /// <summary>工作流实例事实（产品 <c>iteration.workflow</c> 的上下文投影）。</summary>
    public const string Workflow = "iteration.workflow";

    /// <summary>解析后的计划（产品 <c>iteration.plan</c>）。</summary>
    public const string Plan = "iteration.plan";

    /// <summary>上下文帧（产品 <c>iteration.context.frame</c>；引用 + 选择器 + 指纹）。</summary>
    public const string ContextFrame = "iteration.context.frame";

    /// <summary>变更提案（产品 <c>iteration.changeset</c>）。</summary>
    public const string ChangeSet = "iteration.changeset";

    /// <summary>变更应用日志（产品 <c>iteration.change.journal</c>）。</summary>
    public const string ChangeJournal = "iteration.change.journal";

    /// <summary>验证报告（产品 <c>iteration.verify.report</c>）。</summary>
    public const string VerifyReport = "iteration.verify.report";

    /// <summary>目标裁决（产品 <c>iteration.goal.verdict</c>）。</summary>
    public const string GoalVerdict = "iteration.goal.verdict";

    /// <summary>结算记录（产品 <c>iteration.finalization</c>：事实存在性，不阻断）。</summary>
    public const string FinalizationRecord = "iteration.finalization";

    /// <summary>单阶段结果键（与 <c>PipelineSession</c> 的写入口径一致）。</summary>
    public static string StageResult(string stageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageName);
        return $"stage.{stageName}.result";
    }
}
