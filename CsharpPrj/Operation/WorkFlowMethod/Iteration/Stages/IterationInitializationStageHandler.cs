namespace WorkflowExecution.Iteration.Stages;

/// <summary>
/// Initialization 段：建立工作流实例事实与空执行计划（已存在不覆盖 ⇒ 装配可重入）。
/// <para>失败姿态 = FailFast：异常转为 <see cref="ExecutionResult.Failure"/>，不得静默成功。</para>
/// </summary>
public sealed class IterationInitializationStageHandler : IIterationStageHandler
{
    public Task<ExecutionResult> ExecuteAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            if (!context.Items.TryGetValue(IterationContextKeys.Workflow, out var workflow)
                || workflow is not IterationWorkflowInstance)
            {
                context.Items[IterationContextKeys.Workflow] =
                    new IterationWorkflowInstance(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow);
            }

            if (!context.Items.ContainsKey(IterationContextKeys.ExecutionPlan))
            {
                var instanceId = context.Items[IterationContextKeys.Workflow] is IterationWorkflowInstance instance
                    ? instance.InstanceId
                    : "unknown";

                // 空计划 = Execution 段成功空跑（CentralPipeline 既有语义），不是伪造步骤。
                context.Items[IterationContextKeys.ExecutionPlan] = new TConfig.ExecutionPlan
                {
                    Id = $"plan_iteration_{instanceId}",
                    Name = "Iteration",
                };
            }

            return Task.FromResult(ExecutionResult.Success(null));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ExecutionResult.Failure($"Initialization 失败：{ex.Message}", ex));
        }
    }
}
