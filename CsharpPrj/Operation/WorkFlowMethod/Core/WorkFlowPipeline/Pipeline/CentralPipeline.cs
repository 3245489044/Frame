using System.Diagnostics;
using BasicExecutionResult = TConfig.ExecutionResult;
using ExecutionFramework.Abstractions;
using ExecutionFramework.Engine;
using WorkFlowMethod.Diagnostics;

namespace WorkflowExecution.Pipeline;

public class CentralPipeline : PipelineBase
{
    private readonly IStepExecutor _stepExecutor;

    public CentralPipeline(
        IStepExecutor stepExecutor,
        IFunctionExecutor atomExecutor,
        IEnumerable<IPipelineStage>? additionalStages = null)
        : base("CentralPipeline", BuildFixedStages(stepExecutor, additionalStages, CreateOrchestrator(atomExecutor)))
    {
        _stepExecutor = stepExecutor ?? throw new ArgumentNullException(nameof(stepExecutor));
    }

    private static List<IPipelineStage> BuildFixedStages(
        IStepExecutor stepExecutor,
        IEnumerable<IPipelineStage>? additionalStages,
        RgeExecutionOrchestrator orchestrator)
    {
        var stages = new List<IPipelineStage>
        {
            new StageRunner(PipelineStageNames.Initialization, 0, ExecuteInitializationAsync),
            new StageRunner(PipelineStageNames.Execution, 2,
                (ctx, ct) => ExecuteExecutionAsync(ctx, ct, orchestrator)),
            new StageRunner(PipelineStageNames.Finalization, 4, ExecuteFinalizationAsync),
        };

        var injected = additionalStages?.ToList();
        if (injected is null || injected.Count == 0)
        {
            return stages;
        }

        // 同名去重：注入段覆盖固定段（保留注入方 Order），避免同一阶段执行两次。
        var injectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stage in injected)
        {
            if (!string.IsNullOrWhiteSpace(stage.Name))
            {
                injectedNames.Add(stage.Name);
            }
        }

        stages.RemoveAll(stage => injectedNames.Contains(stage.Name));
        stages.AddRange(injected);
        return stages;
    }

    private static RgeExecutionOrchestrator CreateOrchestrator(IFunctionExecutor atomExecutor)
        => new RgeExecutionOrchestrator(RgeGraphSchedulerExtensions.CreateDefault(atomExecutor));

    public PipelineSession CreateSession()
    {
        var stages = GetResolvedStages();
        return new PipelineSession(stages);
    }


    protected static Task<BasicExecutionResult> ExecuteInitializationAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(BasicExecutionResult.Success(null));
    }

    protected static Task<BasicExecutionResult> ExecuteFinalizationAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(BasicExecutionResult.Success(null));
    }

    private static async Task<BasicExecutionResult> ExecuteExecutionAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken,
        RgeExecutionOrchestrator orchestrator)
    {
        if (!context.Items.TryGetValue("ExecutionPlan", out var planObj) || planObj is not TConfig.ExecutionPlan plan)
        {
            return BasicExecutionResult.Success(null);
        }

        if (plan.Steps.Count == 0)
        {
            return BasicExecutionResult.Success(null);
        }

        WorkFlowMethodLog.Log("CentralPipeline_Execution_start",
            new { StepCount = plan.Steps.Count });

        var result = await orchestrator.OrchestrateAsync(plan, context, cancellationToken);

        if (!result.IsSuccess)
        {
            WorkFlowMethodLog.Log("CentralPipeline_Execution_error",
                new { Error = result.ErrorMessage });
        }

        return result;
    }
}