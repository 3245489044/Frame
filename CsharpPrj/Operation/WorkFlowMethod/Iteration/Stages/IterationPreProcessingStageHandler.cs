namespace WorkflowExecution.Iteration.Stages;

/// <summary>
/// PreProcessing 段：基于既有事实构建上下文帧；缺失源逐项登记到 <see cref="IterationContextFrame.Dropped"/>。
/// <para>失败姿态 = FailFast：<c>iteration.workflow</c> 缺失即失败（Initialization 未执行）。</para>
/// </summary>
public sealed class IterationPreProcessingStageHandler : IIterationStageHandler
{
    private static readonly string[] DeclaredSources =
    {
        IterationContextKeys.Workflow,
        IterationContextKeys.ExecutionPlan,
        IterationContextKeys.Plan,
        IterationContextKeys.ChangeSet,
    };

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
                return Task.FromResult(ExecutionResult.Failure(
                    "iteration.workflow 缺失（Initialization 未执行）"));
            }

            var sources = new List<string>(DeclaredSources.Length);
            var dropped = new List<string>(DeclaredSources.Length);
            foreach (var key in DeclaredSources)
            {
                if (context.Items.ContainsKey(key))
                {
                    sources.Add(key);
                }
                else
                {
                    dropped.Add(key);
                }
            }

            // 指纹：当前无稳定序列化事实，保持 null（不伪造）。
            context.Items[IterationContextKeys.ContextFrame] =
                new IterationContextFrame(sources, dropped, Fingerprint: null);

            return Task.FromResult(ExecutionResult.Success(null));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ExecutionResult.Failure($"PreProcessing 失败：{ex.Message}", ex));
        }
    }
}
