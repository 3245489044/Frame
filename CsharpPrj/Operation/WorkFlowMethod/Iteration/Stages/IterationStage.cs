using WorkflowExecution.Pipeline;

namespace WorkflowExecution.Iteration.Stages;

/// <summary>
/// 阶段适配器（**唯一适配形态**）：把 <see cref="IIterationStageHandler"/> 接成 <see cref="IPipelineStage"/>。
/// <para>纪律：适配器零业务、零状态；序与失败姿态均取自 <see cref="IterationStageSlot"/>。</para>
/// </summary>
public sealed class IterationStage : IPipelineStage
{
    private readonly IIterationStageHandler _handler;

    public IterationStage(IterationStageSlot slot, IIterationStageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(slot);
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        Name = slot.Name;
        Order = slot.Order;
    }

    public string Name { get; }

    public float Order { get; }

    public Task<ExecutionResult> ExecuteAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken = default)
        => _handler.ExecuteAsync(context, cancellationToken);
}
