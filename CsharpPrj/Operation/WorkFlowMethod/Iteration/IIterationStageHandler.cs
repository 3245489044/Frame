namespace WorkflowExecution.Iteration;

/// <summary>
/// Iteration 阶段实现端口（**唯一阶段实现形态**）：阶段适配器只做转发，业务在实现方。
/// <para>
/// 纪律：① 入参只给 <see cref="TConfig.IExecutionContext"/>，阶段间不传对象引用（设计 K5）；
/// ② 失败必须返回 <see cref="TConfig.ExecutionResult.IsSuccess"/>=false 并带错误文本（禁静默成功）；
/// ③ 空计划 = 成功空跑，不得改为异常（<c>CentralPipeline</c> 既有语义）。
/// </para>
/// </summary>
public interface IIterationStageHandler
{
    /// <summary>执行一个阶段。</summary>
    Task<ExecutionResult> ExecuteAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>空实现（P0 骨架默认）：成功空跑，仅落阶段结果键。</summary>
public sealed class NoOpIterationStageHandler : IIterationStageHandler
{
    /// <summary>无状态单例（禁按调用点各自 new）。</summary>
    public static NoOpIterationStageHandler Instance { get; } = new();

    public Task<ExecutionResult> ExecuteAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ExecutionResult.Success(null));
}

/// <summary>
/// 注入型阶段实现集（当前 = Initialization / PreProcessing / PostProcessing / Finalization 四段）。
/// <para>
/// <c>Execution</c> 由 <c>CentralPipeline</c> 自带（Order=2，独占消费 ExecutionPlan），
/// 本集不登记该段，避免同一阶段出现两次（同名去重仍作为防线保留）。
/// </para>
/// </summary>
public sealed record IterationStageHandlers(
    IIterationStageHandler Initialization,
    IIterationStageHandler PreProcessing,
    IIterationStageHandler PostProcessing,
    IIterationStageHandler Finalization)
{
    /// <summary>全空实现（骨架期装配面；行为 = 成功空跑）。</summary>
    public static IterationStageHandlers NoOp { get; } = new(
        NoOpIterationStageHandler.Instance,
        NoOpIterationStageHandler.Instance,
        NoOpIterationStageHandler.Instance,
        NoOpIterationStageHandler.Instance);
}
