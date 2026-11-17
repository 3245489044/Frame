namespace WorkflowExecution.Iteration.Stages;

/// <summary>
/// Finalization 段：只记录事实是否存在（RecordOnly），恒成功、不阻断。
/// <para>本段不补判、不重写 <c>iteration.goal.verdict</c>（裁决权威在 PostProcessing）。</para>
/// </summary>
public sealed class IterationFinalizationStageHandler : IIterationStageHandler
{
    public Task<ExecutionResult> ExecuteAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Items[IterationContextKeys.FinalizationRecord] = new IterationFinalizationRecord(
            HasChangeJournal: context.Items.ContainsKey(IterationContextKeys.ChangeJournal),
            HasVerifyReport: context.Items.ContainsKey(IterationContextKeys.VerifyReport),
            HasGoalVerdict: context.Items.ContainsKey(IterationContextKeys.GoalVerdict));

        return Task.FromResult(ExecutionResult.Success(null));
    }
}
