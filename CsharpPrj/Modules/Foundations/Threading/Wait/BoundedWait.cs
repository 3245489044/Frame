using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Threading;

/// <summary>
/// 有界等待的唯一执行体：按 <see cref="WaitBound"/> 等待完成/取消/放弃，结果一律以
/// <see cref="TimeoutResult{T}"/> 表达（不抛超时、不静默挂住调用线程）。
/// <para>与 <see cref="TimeoutRunner"/> 的分工：后者约束异步委托的预算，本类约束**已经在等进行**的
/// 完成信号（BeginInvoke/IAsyncResult/Task），补上"同步封送没有放弃出口"的缺口。</para>
/// <para>放弃（<see cref="TimeoutOutcome.Abandoned"/>）时被等待方可能仍在执行：其结果由被等待方自行收敛，
/// 调用方不得据此推断"没发生"（对齐 NoSilentOutlet：放弃必须可见）。</para>
/// </summary>
public static class BoundedWait
{
    /// <summary>同步等待一个任务完成（阻塞调用线程；不进入异步上下文）。</summary>
    /// <param name="task">被等待任务。</param>
    /// <param name="bound">上界声明（未声明/无界无理由 ⇒ 抛）。</param>
    /// <param name="cancellationToken">外部取消（优先于上界，归因为 Cancelled）。</param>
    /// <param name="onWarn">告警回调（每个告警节拍一次；异常被隔离，不影响等待）。</param>
    public static TimeoutResult<T> Wait<T>(
        Task<T> task,
        WaitBound bound,
        CancellationToken cancellationToken = default,
        Action<WaitBound, TimeSpan>? onWarn = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        bound.Validate();

        var clock = Stopwatch.StartNew();
        var handle = ((IAsyncResult)task).AsyncWaitHandle;
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new TimeoutResult<T>(TimeoutOutcome.Cancelled, default, null, clock.Elapsed);
            }

            var slice = Slice(bound, clock.ElapsedMilliseconds);
            if (slice == 0)
            {
                return Abandoned<T>(bound, clock.Elapsed);
            }

            // 索引 0 = 完成；1 = 取消信号。
            var index = WaitHandle.WaitAny(new[] { handle, cancellationToken.WaitHandle }, slice);
            if (index == 0) break;
            if (index == 1) continue;      // 下一轮由 IsCancellationRequested 归因
            Warn(bound, clock.Elapsed, onWarn);
        }

        try
        {
            return new TimeoutResult<T>(TimeoutOutcome.Completed, task.GetAwaiter().GetResult(), null, clock.Elapsed);
        }
        catch (OperationCanceledException)
        {
            return new TimeoutResult<T>(TimeoutOutcome.Cancelled, default, null, clock.Elapsed);
        }
        catch (Exception ex)
        {
            return new TimeoutResult<T>(TimeoutOutcome.Failed, default, ex, clock.Elapsed);
        }
    }

    /// <summary>同步等待一个无返回值任务完成。</summary>
    public static TimeoutResult<bool> Wait(
        Task task,
        WaitBound bound,
        CancellationToken cancellationToken = default,
        Action<WaitBound, TimeSpan>? onWarn = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Wait(Wrap(task), bound, cancellationToken, onWarn);
    }

    /// <summary>异步等待一个任务完成（不阻塞线程；放弃时任务继续运行）。</summary>
    public static async Task<TimeoutResult<T>> AwaitAsync<T>(
        Task<T> task,
        WaitBound bound,
        CancellationToken cancellationToken = default,
        Action<WaitBound, TimeSpan>? onWarn = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        bound.Validate();

        var clock = Stopwatch.StartNew();
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), cancelled)
            : default(CancellationTokenRegistration);

        while (!task.IsCompleted)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new TimeoutResult<T>(TimeoutOutcome.Cancelled, default, null, clock.Elapsed);
            }

            var slice = Slice(bound, clock.ElapsedMilliseconds);
            if (slice == 0)
            {
                return Abandoned<T>(bound, clock.Elapsed);
            }

            var winner = await Task.WhenAny(task, Task.Delay(slice), cancelled.Task).ConfigureAwait(false);
            if (ReferenceEquals(winner, task)) break;
            if (ReferenceEquals(winner, cancelled.Task) || cancellationToken.IsCancellationRequested)
            {
                return new TimeoutResult<T>(TimeoutOutcome.Cancelled, default, null, clock.Elapsed);
            }

            Warn(bound, clock.Elapsed, onWarn);
        }

        try
        {
            return new TimeoutResult<T>(TimeoutOutcome.Completed, await task.ConfigureAwait(false), null, clock.Elapsed);
        }
        catch (OperationCanceledException)
        {
            return new TimeoutResult<T>(TimeoutOutcome.Cancelled, default, null, clock.Elapsed);
        }
        catch (Exception ex)
        {
            return new TimeoutResult<T>(TimeoutOutcome.Failed, default, ex, clock.Elapsed);
        }
    }

    /// <summary>下一片等待时长；返回 0 表示已到放弃上界。</summary>
    private static int Slice(WaitBound bound, long elapsedMs)
    {
        if (!bound.IsBounded)
        {
            return bound.EffectiveWarnAfterMs;
        }

        var remaining = bound.GiveUpAfterMs - (int)elapsedMs;
        if (remaining <= 0) return 0;
        return Math.Max(1, Math.Min(bound.EffectiveWarnAfterMs, remaining));
    }

    private static TimeoutResult<T> Abandoned<T>(WaitBound bound, TimeSpan elapsed)
        => new(
            TimeoutOutcome.Abandoned,
            default,
            new TimeoutException($"{bound.Label} 超过上界 {bound.GiveUpAfterMs}ms 未完成：放弃等待（被等方可能仍在执行）"),
            elapsed);

    private static void Warn(WaitBound bound, TimeSpan elapsed, Action<WaitBound, TimeSpan>? onWarn)
    {
        if (onWarn is null) return;
        try
        {
            onWarn(bound, elapsed);
        }
        catch
        {
            // 诊断回调不得反向打断等待（异常由回调方自行记录）。
        }
    }

    private static async Task<bool> Wrap(Task task)
    {
        await task.ConfigureAwait(false);
        return true;
    }
}
