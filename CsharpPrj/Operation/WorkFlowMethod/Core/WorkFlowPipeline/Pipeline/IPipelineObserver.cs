namespace WorkflowExecution.Pipeline;

/// <summary>
/// 管线观测端口（可选）：只观测阶段边界，不参与执行、不改变结果。
/// <para>
/// 框架层合同禁含领域语义词（实例/工作流身份由实现方从 <see cref="TConfig.IExecutionContext"/> 取），
/// 装配方经 <see cref="PipelineContextKeys.Observer"/> 注入；未注入 ⇔ 零行为变化。
/// </para>
/// <para>实现方不得抛：抛出会被管线吞并记日志（观测失败不得影响执行）。</para>
/// </summary>
public interface IPipelineObserver
{
    /// <summary>阶段开始。</summary>
    void StageStarted(TConfig.IExecutionContext context, string stageName, float order, DateTimeOffset atUtc);

    /// <summary>阶段结束（成功或失败均回调；取消/异常路径同样回调）。</summary>
    void StageCompleted(
        TConfig.IExecutionContext context,
        string stageName,
        float order,
        bool success,
        string? error,
        long elapsedMs,
        DateTimeOffset atUtc);
}
