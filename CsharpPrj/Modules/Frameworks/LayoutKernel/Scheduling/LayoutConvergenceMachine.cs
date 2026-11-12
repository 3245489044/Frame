#nullable enable

using System;
using System.Collections.Concurrent;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace Modules.Frameworks.LayoutKernel.Scheduling;

/// <summary>退避推进结果：已推进 / 退避窗口内等待 / 预算耗尽。</summary>
public enum RetryAdvance
{
    Advanced,
    Deferred,
    Exhausted
}

/// <summary>
/// 确定性收敛状态机：每 scope 的收敛状态、退避次数与下一次允许重试时间。
/// <para>阈值与退避序列只在 <see cref="LayoutConvergencePolicy"/> 声明；时钟经 <see cref="ILayoutClock"/> 注入。</para>
/// <para>UI 单消费者，写只发生在宿主线程；读仅用于诊断。</para>
/// </summary>
public sealed class LayoutConvergenceMachine
{
    private sealed record Track(LayoutConvergenceState State, int RetryAttempt, long NextRetryAtMs);

    private readonly ConcurrentDictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILayoutClock _clock;

    public LayoutConvergenceMachine(ILayoutClock clock)
        => _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>
    /// 置 scope 收敛状态（幂等）。Converged/Blocked 视作「本轮事件结束」——复位退避计数，
    /// 使下一次独立未就绪事件拥有完整预算（避免历史失败污染后续瞬态）。
    /// </summary>
    public void SetState(string scope, LayoutConvergenceState state)
    {
        var track = _tracks.GetOrAdd(scope, _ => new Track(state, 0, 0));
        bool resetBudget = state is LayoutConvergenceState.Converged or LayoutConvergenceState.Blocked;
        if (track.State == state && (!resetBudget || track.RetryAttempt == 0))
            return;
        _tracks[scope] = track with
        {
            State = state,
            RetryAttempt = resetBudget ? 0 : track.RetryAttempt,
            NextRetryAtMs = resetBudget ? 0 : track.NextRetryAtMs
        };
    }

    /// <summary>
    /// 推进 Retrying 退避一次：按 <see cref="LayoutConvergencePolicy.NextBackoff"/> 的真实时间窗推进，
    /// 窗口内重复调用一律 Deferred（不重排、不耗预算）；超出序列长度 → Exhausted。
    /// </summary>
    public RetryAdvance TryAdvance(string scope)
    {
        var track = _tracks.GetOrAdd(scope,
            _ => new Track(LayoutConvergenceState.Retrying, 0, 0));
        long now = _clock.NowMs;
        if (now < track.NextRetryAtMs)
            return RetryAdvance.Deferred;

        // 唯一终止判据：ShouldAbandon；NextBackoff 仅提供延时窗口。
        if (LayoutConvergencePolicy.ShouldAbandon(track.RetryAttempt))
            return RetryAdvance.Exhausted;

        var backoffSeconds = LayoutConvergencePolicy.NextBackoff(track.RetryAttempt);
        if (backoffSeconds == null)
            return RetryAdvance.Exhausted;

        _tracks[scope] = track with
        {
            State = LayoutConvergenceState.Retrying,
            RetryAttempt = track.RetryAttempt + 1,
            NextRetryAtMs = now + backoffSeconds.Value * 1000L
        };
        return RetryAdvance.Advanced;
    }

    public int AttemptOf(string scope)
        => _tracks.TryGetValue(scope, out var track) ? track.RetryAttempt : 0;

    /// <summary>诊断：scope 当前收敛状态（未跟踪视为已收敛）。</summary>
    public LayoutConvergenceState GetState(string scope)
        => _tracks.TryGetValue(scope, out var track) ? track.State : LayoutConvergenceState.Converged;

    /// <summary>
    /// 预算耗尽重排判定（调度器注入）：仅 Retrying 可重试；
    /// 未跟踪 scope 视为可重试（默认 true），避免预算耗尽后 scope 静默滞留。
    /// </summary>
    public bool ShouldRetry(string scope)
        => !_tracks.TryGetValue(scope, out var track) || track.State == LayoutConvergenceState.Retrying;

    public bool IsAbandoned(string scope)
        => _tracks.TryGetValue(scope, out var track) && track.State == LayoutConvergenceState.Abandoned;

    /// <summary>解除 Abandoned 隔离（复位为未跟踪 = Converged 默认）。</summary>
    public void Revive(string scope) => _tracks.TryRemove(scope, out _);

    /// <summary>重置单 scope 收敛状态（注册/销毁路径）。</summary>
    public void Reset(string scope) => _tracks.TryRemove(scope, out _);

    public void Clear() => _tracks.Clear();
}
