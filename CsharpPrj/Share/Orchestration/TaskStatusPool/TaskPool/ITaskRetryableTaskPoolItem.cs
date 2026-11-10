namespace Share.TaskStatusPool.TaskPool;

/// <summary>
/// 可选能力：任务声明「失败后可重入队」的尝试上限（缺省 = 不实现 ⇒ 不重试）。
/// <para>语义边界：重试 = 新的执行单元（重新走 NotStarted → Running），不是同一执行内的循环；
/// 上限用尽 ⇒ 落终态 <see cref="TaskExecutionStatus.Faulted"/>（deadletter 复用既有传递键出口）。</para>
/// </summary>
public interface ITaskRetryableTaskPoolItem
{
    /// <summary>失败后允许的额外重入队次数（0 = 不重试）。</summary>
    int MaxRetries { get; }
}
