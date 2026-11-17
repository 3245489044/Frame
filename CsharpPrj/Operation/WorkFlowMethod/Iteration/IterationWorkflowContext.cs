using WorkflowExecution.Iteration.Stages;

namespace WorkflowExecution.Iteration;

/// <summary>
/// 会话实例事实的**唯一确保入口**：Initialization 段与宿主入口共用（已存在不覆盖 ⇒ 可重入）。
/// <para>
/// 为什么必须在宿主侧也调用：管线观测口在阶段执行**之前**回调，若 Initialization 才建实例，
/// 首阶段事实会落到占位实例上，同一轮运行被拆成两本账（假 running + 实例槽泄漏）。
/// </para>
/// </summary>
public static class IterationWorkflowContext
{
    public static IterationWorkflowInstance Ensure(TConfig.IExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items.TryGetValue(IterationContextKeys.Workflow, out var existing)
            && existing is IterationWorkflowInstance instance)
            return instance;

        var created = new IterationWorkflowInstance(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow);
        context.Items[IterationContextKeys.Workflow] = created;
        return created;
    }
}