using System;
using System.Diagnostics;
using System.Threading;

namespace Modules.Threading;

/// <summary>
/// 统一时间预算作用域（U-1）：把「相位 + 预算 + 是否超界 + 超界归因」收敛为一处。
/// <para>只读 BCL 单调时钟；不创建定时器、不阻塞线程。预算为 0/负 ⇒ 不启用（等价旧行为）。</para>
/// </summary>
public readonly struct DeadlineScope : IDisposable
{
    private readonly long _startTicks;
    private readonly long _budgetTicks;
    /// <summary>初始预算（用于累计延长的上限判定；不随 <see cref="Extend"/> 变化）。</summary>
    private readonly long _baseBudgetTicks;
    private readonly CancellationToken _outer;

    private DeadlineScope(string phase, long startTicks, long budgetTicks, long baseBudgetTicks, CancellationToken outer)
    {
        Phase = phase;
        _startTicks = startTicks;
        _budgetTicks = budgetTicks;
        _baseBudgetTicks = baseBudgetTicks;
        _outer = outer;
    }

    /// <summary>相位名（超界归因唯一来源）。</summary>
    public string Phase { get; }

    /// <summary>预算是否启用（0/负预算 ⇒ false）。</summary>
    public bool IsActive => _budgetTicks > 0;

    /// <summary>是否已超界（预算耗尽或外部取消）。</summary>
    public bool Expired
        => IsActive && (_outer.IsCancellationRequested || Remaining <= TimeSpan.Zero);

    /// <summary>
    /// 超界是否由**外部取消**造成（追加语义：不改变 <see cref="Expired"/> 及其既有消费方行为）。
    /// <para>仅在 <see cref="Expired"/> 为真时有意义：取消 ≠ 本拍超预算，降级归因必须分列，
    /// 否则「取消」会污染「超界/帧源缺失」的分子。</para>
    /// </summary>
    public bool Canceled => IsActive && _outer.IsCancellationRequested;

    /// <summary>超界相位（未超界 ⇒ null；禁止静默继续）。</summary>
    public string? ExpiredPhase => Expired ? Phase : null;

    /// <summary>剩余预算（未启用 ⇒ <see cref="TimeSpan.MaxValue"/>）。</summary>
    public TimeSpan Remaining
    {
        get
        {
            if (!IsActive) return TimeSpan.MaxValue;
            var elapsed = Stopwatch.GetTimestamp() - _startTicks;
            var remaining = _budgetTicks - elapsed;
            return remaining <= 0
                ? TimeSpan.Zero
                : TimeSpan.FromSeconds((double)remaining / Stopwatch.Frequency);
        }
    }

    /// <summary>剩余毫秒（未启用 ⇒ <see cref="int.MaxValue"/>）。</summary>
    public int RemainingMs
    {
        get
        {
            var remaining = Remaining;
            if (remaining == TimeSpan.MaxValue) return int.MaxValue;
            return (int)Math.Min(int.MaxValue, Math.Ceiling(remaining.TotalMilliseconds));
        }
    }

    /// <summary>开启一个预算作用域。</summary>
    /// <param name="phase">相位名（超界时原样归因）。</param>
    /// <param name="budgetMs">预算毫秒（0/负 ⇒ 不启用）。</param>
    /// <param name="outer">外部取消令牌（取消视同超界）。</param>
    public static DeadlineScope Begin(string phase, int budgetMs, CancellationToken outer = default)
    {
        var budgetTicks = Math.Max(0, budgetMs) * (Stopwatch.Frequency / 1000L);
        return new(phase, Stopwatch.GetTimestamp(), budgetTicks, budgetTicks, outer);
    }

    /// <summary>
    /// 追补**已实际发生**的等待时长（只增不减），返回预算加长的副本。
    /// <para>约束（不可放宽）：① 调用方必须传入**实测**毫秒（宿主实测的封送等待），不许估算或常量；
    /// ② 累计追补上限 = 初始预算的 50%，超出部分忽略（仍按剩余预算判过期）；
    /// ③ 已过期（<see cref="Expired"/>）后调用无效——不允许用追补把超界拍"复活"；
    /// ④ 预算未启用（0/负）时不追补。</para>
    /// </summary>
    public DeadlineScope Extend(int measuredMs)
    {
        if (measuredMs <= 0 || !IsActive || Expired) return this;

        var capTicks = _baseBudgetTicks / 2;
        var extendedTicks = _budgetTicks - _baseBudgetTicks;
        var addTicks = measuredMs * (Stopwatch.Frequency / 1000L);
        var allowed = Math.Min(addTicks, Math.Max(0, capTicks - extendedTicks));
        if (allowed <= 0) return this;

        return new(Phase, _startTicks, _budgetTicks + allowed, _baseBudgetTicks, _outer);
    }

    /// <summary>无资源需释放；保留实现以支持 <c>using</c> 形态。</summary>
    public void Dispose()
    {
    }
}
