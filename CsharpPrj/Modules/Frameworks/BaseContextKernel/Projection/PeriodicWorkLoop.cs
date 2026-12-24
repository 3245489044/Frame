namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 尽力而为的周期工作循环：立即执行工作（异常不阻断循环）→ 固定间隔等待（取消即退出）→ 退出前再执行一次收尾。
/// 调度任务本身不绑定取消令牌，由循环体消费取消信号，避免等待中的取消丢失收尾执行。
/// </summary>
public static class PeriodicWorkLoop
{
    public static Task Start(Action work, CancellationToken cancellationToken, int intervalMs = 500, int floorMs = 100)
    {
        ArgumentNullException.ThrowIfNull(work);
        var delayMs = Math.Max(floorMs, intervalMs);
        return Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try { work(); } catch { }
                try { await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            try { work(); } catch { }
        }, CancellationToken.None);
    }
}
