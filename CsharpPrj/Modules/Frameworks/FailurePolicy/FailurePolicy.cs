#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.FailurePolicy;

/// <summary>
/// 失败策略实现（实例持有账本；零静态可变状态）。
/// <para>退避阶梯：<c>baseDelayMs × 2^(failures-1)</c>，上限 <c>maxDelayMs</c>
/// （默认 1s→2s→4s→8s，与既有域内退避逐字一致）。</para>
/// <para><c>escalateAfterFailures</c> 默认 0 = 不升级（保持旧行为）；&gt;0 时连续失败达到该值
/// 返回 <see cref="FailureAction.Escalate"/>。</para>
/// </summary>
public sealed class FailurePolicy : IFailurePolicy
{
    private sealed class State
    {
        public int Failures;
        public long RetryNotBeforeMs;
        public long LastFailureMs;
        public long SuppressedRetries;
    }

    private readonly object _gate = new();
    private readonly Dictionary<FailureKey, State> _states = new();
    private readonly int _baseDelayMs;
    private readonly int _maxDelayMs;
    private readonly int _escalateAfterFailures;

    /// <summary>构造策略；参数非法 ⇒ 抛（不做静默夹紧）。</summary>
    /// <param name="baseDelayMs">一阶退避（毫秒，默认 1000）。</param>
    /// <param name="maxDelayMs">退避上限（毫秒，默认 8000）。</param>
    /// <param name="escalateAfterFailures">连续失败达到该值即升级（0 = 不升级）。</param>
    public FailurePolicy(int baseDelayMs = 1000, int maxDelayMs = 8000, int escalateAfterFailures = 0)
    {
        if (baseDelayMs <= 0) throw new ArgumentOutOfRangeException(nameof(baseDelayMs), baseDelayMs, "一阶退避必须 > 0");
        if (maxDelayMs < baseDelayMs)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDelayMs), maxDelayMs, "退避上限不得小于一阶退避");
        }

        if (escalateAfterFailures < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(escalateAfterFailures), escalateAfterFailures, "升级阈值不得为负");
        }

        _baseDelayMs = baseDelayMs;
        _maxDelayMs = maxDelayMs;
        _escalateAfterFailures = escalateAfterFailures;
    }

    /// <inheritdoc />
    public FailureAction Decide(in FailureKey key, long nowMs, out long retryAfterMs)
    {
        retryAfterMs = 0;
        lock (_gate)
        {
            if (!_states.TryGetValue(key, out var state) || state.Failures == 0) return FailureAction.RetryNow;

            if (_escalateAfterFailures > 0 && state.Failures >= _escalateAfterFailures)
            {
                return FailureAction.Escalate;
            }

            if (nowMs >= state.RetryNotBeforeMs) return FailureAction.RetryNow;

            retryAfterMs = state.RetryNotBeforeMs - nowMs;
            return FailureAction.RetryAfter;
        }
    }

    /// <inheritdoc />
    public void NoteSuppressed(in FailureKey key)
    {
        lock (_gate)
        {
            Of(key).SuppressedRetries++;
        }
    }

    /// <inheritdoc />
    public void NoteFailure(in FailureKey key, long nowMs)
    {
        lock (_gate)
        {
            var state = Of(key);
            if (state.Failures < 4) state.Failures++;
            state.LastFailureMs = nowMs;
            state.RetryNotBeforeMs = nowMs + DelayOf(state.Failures);
        }
    }

    /// <inheritdoc />
    public void NoteSuccess(in FailureKey key)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(key, out var state)) return;
            state.Failures = 0;
            state.RetryNotBeforeMs = 0;
        }
    }

    /// <inheritdoc />
    public FailureStats Stats(in FailureKey key)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(key, out var state)) return new FailureStats(0, 0, 0, 0);
            return new FailureStats(state.Failures, state.SuppressedRetries, state.RetryNotBeforeMs, state.LastFailureMs);
        }
    }

    private State Of(in FailureKey key)
    {
        if (!_states.TryGetValue(key, out var state))
        {
            state = new State();
            _states[key] = state;
        }

        return state;
    }

    private int DelayOf(int failures)
    {
        if (failures <= 0) return 0;
        var shift = Math.Min(failures - 1, 3);
        var delay = (long)_baseDelayMs << shift;
        return delay >= _maxDelayMs ? _maxDelayMs : (int)delay;
    }
}
