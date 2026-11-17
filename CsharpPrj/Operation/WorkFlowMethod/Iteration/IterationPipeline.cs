using ExecutionFramework.Abstractions;
using WorkflowExecution.Iteration.Stages;
using WorkflowExecution.Pipeline;

namespace WorkflowExecution.Iteration;

/// <summary>
/// Iteration 管线装配（**唯一执行骨架入口**）：直接复用 <see cref="CentralPipeline"/>，
/// 只把 PreProcessing / PostProcessing 作为 <c>additionalStages</c> 注入 —— 不新造第二条执行链（设计 K1）。
/// </summary>
public static class IterationPipeline
{
    /// <summary>
    /// 构造注入阶段集（序与失败姿态取自 <see cref="IterationStageCatalog"/>）。
    /// </summary>
    public static IReadOnlyList<IPipelineStage> CreateAdditionalStages(IterationStageHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);

        var stages = new List<IPipelineStage>(2);
        foreach (var slot in IterationStageCatalog.InjectedSlots)
        {
            var handler = string.Equals(slot.Name, PipelineStageNames.PreProcessing, StringComparison.OrdinalIgnoreCase)
                ? handlers.PreProcessing
                : handlers.PostProcessing;

            stages.Add(new IterationStage(slot, handler));
        }

        return stages;
    }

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

        return new CentralPipeline(stepExecutor, atomExecutor, CreateAdditionalStages(handlers));
    }
}
