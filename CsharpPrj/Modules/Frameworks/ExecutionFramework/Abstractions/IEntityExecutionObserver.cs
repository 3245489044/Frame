namespace ExecutionFramework.Abstractions;

/// <summary>
/// 实体执行观测端口（可选）：只观测「实体开始/结束」边界，不参与执行、不改变结果。
/// <para>
/// 与管线观测口同口径：未注入 ⇔ 零行为变化；实现方不得抛（抛出由调度器吞并记 Trace）。
/// 身份用 (entityUid, name) 成对给出：uid 由图构建侧生成，name 取自步骤声明；
/// 消费方不得只取其一反推身份（同名步骤的可见化由声明侧保证唯一）。
/// </para>
/// </summary>
public interface IEntityExecutionObserver
{
    /// <summary>实体开始执行。</summary>
    void EntityStarted(TConfig.IExecutionContext context, string entityUid, string name, DateTimeOffset atUtc);

    /// <summary>实体结束（成功/失败/取消同口径；异常路径同样回调）。</summary>
    void EntityCompleted(
        TConfig.IExecutionContext context,
        string entityUid,
        string name,
        bool success,
        string? error,
        long elapsedMs,
        DateTimeOffset atUtc);
}