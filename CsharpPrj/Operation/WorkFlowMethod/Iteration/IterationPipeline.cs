using ExecutionFramework.Abstractions;
using WorkflowExecution.Iteration.Stages;
using WorkflowExecution.Pipeline;

namespace WorkflowExecution.Iteration;

/// <summary>
/// Iteration 管线装配（**唯一执行骨架入口**）：直接复用 <see cref="CentralPipeline"/>，
/// 只把四段（Initialization / PreProcessing / PostProcessing / Finalization）作为 <c>additionalStages</c> 注入
/// —— 不新造第二条执行链（设计 K1）。
/// </summary>
public static class IterationPipeline
{
    /// <summary>
    /// 构造注入阶段集（序与失败姿态取自 <see cref="IterationStageCatalog"/>）。
    /// </summary>
    public static IReadOnlyList<IPipelineStage> CreateAdditionalStages(IterationStageHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);

        var stages = new List<IPipelineStage>(4);
        foreach (var slot in IterationStageCatalog.InjectedSlots)
        {
            var handler = slot.Name switch
            {
                PipelineStageNames.Initialization => handlers.Initialization,
                PipelineStageNames.PreProcessing => handlers.PreProcessing,
                PipelineStageNames.PostProcessing => handlers.PostProcessing,
                PipelineStageNames.Finalization => handlers.Finalization,
                _ => throw new InvalidOperationException(
                    $"未登记的注入阶段 '{slot.Name}'（合法值: {string.Join(",", PipelineStageNames.AllStages)}）"),
            };

            stages.Add(new IterationStage(slot, handler));
        }

        return stages;
    }

    /// <summary>
    /// 四段真实实现的默认装配（会话入口使用；骨架期占位实现改由调用方显式传 <see cref="IterationStageHandlers.NoOp"/>）。
    /// </summary>
    public static CentralPipeline CreateDefault(
        IStepExecutor stepExecutor,
        IFunctionExecutor atomExecutor)
        => Create(
            stepExecutor,
            atomExecutor,
            new IterationStageHandlers(
                new IterationInitializationStageHandler(),
                new IterationPreProcessingStageHandler(),
                new IterationPostProcessingStageHandler(),
                new IterationFinalizationStageHandler()));

    /// <summary>
    /// 装配 CentralPipeline（固定三段的失败姿态与语义保持原样）。会话经 <see cref="CentralPipeline.CreateSession"/> 取。
    /// </summary>
    public static CentralPipeline Create(
        IStepExecutor stepExecutor,
        IFunctionExecutor atomExecutor,
        IterationStageHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(stepExecutor);
        ArgumentNullException.ThrowIfNull(atomExecutor);
        ArgumentNullException.ThrowIfNull(handlers);

        return new CentralPipeline(stepExecutor, atomExecutor, CreateAdditionalStages(handlers));
    }
}
