using System;

namespace Modules.Concurrency;

/// <summary>瞬态观测裁决（第三态）：节奏问题不再等价于「无限重试」。</summary>
public enum TransientVerdict
{
    /// <summary>仍在额度内：下一拍重试。</summary>
    Retry,

    /// <summary>连续同因达软上限：一次性降级，本拍不重试。</summary>
    Degrade,

    /// <summary>达硬上限：按失败处置。</summary>
    Fail,
}

/// <summary>
/// 瞬态预算（U-3）：把 <c>IsTransient(reason) ⇒ 永远 Retry</c> 改为有额度的状态。
/// <para>线程安全；实例态（禁进程静态全局），按内容键/尺寸键各持一份。成功一次即 <see cref="Reset"/>。</para>
/// </summary>
public sealed class TransientBudget
{
    private readonly object _gate = new();
    private readonly int _softLimit;
    private readonly int _hardLimit;
    private string? _reason;
    private int _count;
    private bool _degraded;

    /// <summary>构造。</summary>
    /// <param name="kind">预算类别（诊断用，例如 readback）。</param>
    /// <param name="softLimit">连续同因软上限（达到 ⇒ Degrade 一次）。</param>
    /// <param name="hardLimit">硬上限（达到 ⇒ Fail）。</param>
    public TransientBudget(string kind, int softLimit = 3, int hardLimit = 8)
    {
        Kind = string.IsNullOrEmpty(kind) ? "transient" : kind;
        _softLimit = Math.Max(1, softLimit);
        _hardLimit = Math.Max(_softLimit, hardLimit);
    }

    /// <summary>预算类别。</summary>
    public string Kind { get; }

    /// <summary>当前连续计数。</summary>
    public int Count
    {
        get { lock (_gate) return _count; }
    }

    /// <summary>当前连续原因。</summary>
    public string? Reason
    {
        get { lock (_gate) return _reason; }
    }

    /// <summary>观测一次瞬态原因。</summary>
    /// <param name="reason">失败原因码。</param>
    public TransientVerdict Observe(string? reason)
    {
        var key = string.IsNullOrEmpty(reason) ? "unknown" : reason;
        lock (_gate)
        {
            if (!string.Equals(_reason, key, StringComparison.Ordinal))
            {
                _reason = key;
                _count = 1;
                _degraded = false;
            }
            else if (_count < int.MaxValue)
            {
                _count++;
            }

            if (_count >= _hardLimit) return TransientVerdict.Fail;
            if (_count >= _softLimit)
            {
                if (_degraded) return TransientVerdict.Degrade;
                _degraded = true;
                return TransientVerdict.Degrade;
            }

            return TransientVerdict.Retry;
        }
    }

    /// <summary>成功一次：连续计数清零（降级标记同时复位）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _reason = null;
            _count = 0;
            _degraded = false;
        }
    }
}
