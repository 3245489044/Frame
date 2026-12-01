using System;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Governance;

/// <summary>退避曲线（机制层；只描述「第 n 次失败后等多久」，不含任何业务阈值）。</summary>
public enum RetryBackoff
{
    /// <summary>每次失败后等待同一时长。</summary>
    Constant = 0,

    /// <summary>等待时长随失败次数线性增长（initial × n）。</summary>
    Linear = 1,

    /// <summary>等待时长随失败次数平方增长（initial × n²）。</summary>
    Quadratic = 2,

    /// <summary>指数退避（initial × factor^(n-1)）。</summary>
    Exponential = 3,
}

/// <summary>
/// 重试策略（纯值）：尝试上限 + 退避曲线 + 延迟上限。
/// <para><b>单一实现纪律</b>：重试的「等多久」只由本类型计算，调用方禁止手写 <c>100 * (1 &lt;&lt; n)</c> /
/// <c>200 * n * n</c> / <c>50 * n</c> 一类公式；是否可重试仍由调用方给出（本类型不解释异常语义）。</para>
/// </summary>
/// <param name="MaxAttempts">总尝试次数（含首次；&lt;1 拒绝）。</param>
/// <param name="InitialDelay">首次退避基数（≤0 表示不等待）。</param>
/// <param name="Backoff">退避曲线。</param>
/// <param name="Factor">指数曲线的底数（仅 <see cref="RetryBackoff.Exponential"/> 使用）。</param>
/// <param name="MaxDelay">单次退避上限（null = 不封顶）。</param>
public sealed record RetryPolicy(
    int MaxAttempts,
    TimeSpan InitialDelay,
    RetryBackoff Backoff = RetryBackoff.Exponential,
    double Factor = 2.0,
    TimeSpan? MaxDelay = null)
{
    /// <summary>不重试（仅一次尝试、无等待）。</summary>
    public static RetryPolicy None { get; } = new(1, TimeSpan.Zero);

    /// <summary>
    /// 第 <paramref name="failedAttempt"/> 次失败后、进入下一次尝试前的等待时长（1 起）。
    /// </summary>
    public TimeSpan DelayFor(int failedAttempt)
    {
        if (failedAttempt < 1) throw new ArgumentOutOfRangeException(nameof(failedAttempt));
        if (InitialDelay <= TimeSpan.Zero) return TimeSpan.Zero;

        var ms = Backoff switch
        {
            RetryBackoff.Constant => InitialDelay.TotalMilliseconds,
            RetryBackoff.Linear => InitialDelay.TotalMilliseconds * failedAttempt,
            RetryBackoff.Quadratic => InitialDelay.TotalMilliseconds * failedAttempt * failedAttempt,
            _ => InitialDelay.TotalMilliseconds * Math.Pow(Factor, failedAttempt - 1),
        };

        if (MaxDelay is { } cap && ms > cap.TotalMilliseconds) ms = cap.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(ms);
    }
}

/// <summary>
/// 重试执行器（机制唯一实现）：按 <see cref="RetryPolicy"/> 重跑动作、计算并施加退避。
/// <para>纪律：① 取消（调用方令牌）一律穿透，不计作可重试失败；② 最后一次尝试失败原样抛出；
/// ③ 观测/退避回调失败不吞掉业务异常（回调异常照常外抛，由调用方决定）。</para>
/// </summary>
public static class RetryExecutor
{
    /// <summary>异步重试：<paramref name="action"/> 入参为第几次尝试（1 起）。</summary>
    public static async Task<T> RunAsync<T>(
        RetryPolicy policy,
        Func<int, CancellationToken, Task<T>> action,
        Func<Exception, bool>? shouldRetry = null,
        Action<int, Exception, TimeSpan>? onRetry = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(action);
        if (policy.MaxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(policy));

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await action(attempt, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < policy.MaxAttempts && (shouldRetry?.Invoke(ex) ?? true))
            {
                var delay = policy.DelayFor(attempt);
                onRetry?.Invoke(attempt, ex, delay);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>同步重试：<paramref name="action"/> 入参为第几次尝试（1 起）。</summary>
    public static T Run<T>(
        RetryPolicy policy,
        Func<int, T> action,
        Func<Exception, bool>? shouldRetry = null,
        Action<int, Exception, TimeSpan>? onRetry = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(action);
        if (policy.MaxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(policy));

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return action(attempt);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < policy.MaxAttempts && (shouldRetry?.Invoke(ex) ?? true))
            {
                var delay = policy.DelayFor(attempt);
                onRetry?.Invoke(attempt, ex, delay);
                if (delay > TimeSpan.Zero) Thread.Sleep(delay);
            }
        }
    }
}
