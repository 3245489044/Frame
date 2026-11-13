using System;
using System.Diagnostics;
using System.Threading;

namespace Modules.Threading;

/// <summary>
/// 统一时间预算作用域（U-1）：相位 + 预算 + 判据 + 越界证据收敛在一处。
/// <para><b>唯一语义（结构性，不接受第二种解释）</b>：本类型是<b>判据</b>，不是中断。
/// 不建定时器、不抢占线程、不取消任何工作；只在使用者读取时用单调时钟回答
/// 「本相位已消耗的工作时间（<see cref="WorkMs"/>）是否越过预算」。
/// 中断一律由调用方传入的 <c>outer</c> 令牌承担 —— 例如 BoundedWorkLane 用
/// <c>CancelAfter(executionMs)</c> 真正掐断，再用本类型归因。<b>中断只能有 CancellationToken 一个写者，
/// 判据只能有本类型一个写者</b>；本类型再造一个取消源即构成同一事实的第二写者。</para>
/// <para><b>工作时间</b>：<c>work = wall - compensated</c>。<c>compensated</c> 只由 <see cref="Extend"/>
/// 按调用方<b>实测</b>的非工作等待（UI 封送 / 排队）扣减，且扣减总量不得超过已经流逝的墙钟
/// —— 追补只能把「等待」从「工作」里划走，不能凭空造出时间。</para>
/// <para><b>越界必然留证</b>：<see cref="Dispose"/> 在「非取消 ∧ <see cref="OverrunMs"/> &gt; 0」时向
/// <see cref="DeadlineAudit"/> 提交恰好一次观测（判据字段 + 一条日志）。超预算丢帧不再只有调用方
/// 自己记得写才可见；取消导致的结束走调用方的 canceled 归因，不计入超预算分子。</para>
/// <para>预算 0/负 ⇒ 不启用：<see cref="IsActive"/> = false，判据恒不越界（等价旧行为）。</para>
/// </summary>
public sealed class DeadlineScope : IDisposable
{
    private readonly string _phase;
    private readonly long _startTicks;
    private readonly long _budgetTicks;
    private readonly int _budgetMs;
    private readonly CancellationToken _outer;

    private long _compensatedTicks;
    private int _reported;

    private DeadlineScope(string phase, long startTicks, long budgetTicks, int budgetMs, CancellationToken outer)
    {
        _phase = phase;
        _startTicks = startTicks;
        _budgetTicks = budgetTicks;
        _budgetMs = budgetMs;
        _outer = outer;
    }

    /// <summary>相位名（超界归因唯一来源）。</summary>
    public string Phase => _phase;

    /// <summary>预算是否启用（0/负预算 ⇒ false）。</summary>
    public bool IsActive => _budgetTicks > 0;

    /// <summary>声明预算（毫秒；未启用 ⇒ 0）。</summary>
    public int BudgetMs => IsActive ? _budgetMs : 0;

    /// <summary>作用域墙钟时长（毫秒；含等待）。</summary>
    public double WallMs => TicksToMs(Stopwatch.GetTimestamp() - _startTicks);

    /// <summary>已按实测等待扣减掉的时间（毫秒）。</summary>
    public double CompensatedMs => TicksToMs(Interlocked.Read(ref _compensatedTicks));

    /// <summary>工作时间（毫秒）= 墙钟 − 已扣减等待；判据实际比较的就是它。</summary>
    public double WorkMs => TicksToMs(WorkTicks);

    /// <summary>超出预算的工作时间（毫秒；未越界或未启用 ⇒ 0）。</summary>
    public double OverrunMs
    {
        get
        {
            if (!IsActive) return 0;
            var over = WorkTicks - _budgetTicks;
            return over <= 0 ? 0 : TicksToMs(over);
        }
    }

    /// <summary>判据三态（取消是独立标志，不混入越界分子）。</summary>
    public DeadlineDisposition Disposition
        => !IsActive
            ? DeadlineDisposition.Inactive
            : OverrunMs > 0
                ? DeadlineDisposition.OverBudget
                : DeadlineDisposition.WithinBudget;

    /// <summary>是否已超界（工作时间耗尽或外部取消）。</summary>
    public bool Expired
        => IsActive && (_outer.IsCancellationRequested || Remaining <= TimeSpan.Zero);

    /// <summary>
    /// 超界是否由**外部取消**造成（追加语义：不改变 <see cref="Expired"/> 及其既有消费方行为）。
    /// <para>仅在 <see cref="Expired"/> 为真时有意义：取消 ≠ 本拍超预算，降级归因必须分列，
    /// 否则「取消」会污染「超界/帧源缺失」的分子。</para>
    /// </summary>
    public bool Canceled => IsActive && _outer.IsCancellationRequested;

    /// <summary>超界相位（未超界 ⇒ null；禁止静默继续）。</summary>
    public string? ExpiredPhase => Expired ? _phase : null;

    /// <summary>剩余预算（未启用 ⇒ <see cref="TimeSpan.MaxValue"/>）。</summary>
    public TimeSpan Remaining
    {
        get
        {
            if (!IsActive) return TimeSpan.MaxValue;
            var remaining = _budgetTicks - WorkTicks;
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
    /// <param name="outer">外部取消令牌（取消视同超界；真正的中断由它承担，不由本类型承担）。</param>
    public static DeadlineScope Begin(string phase, int budgetMs, CancellationToken outer = default)
    {
        var budgetTicks = Math.Max(0, budgetMs) * (Stopwatch.Frequency / 1000L);
        return new DeadlineScope(phase, Stopwatch.GetTimestamp(), budgetTicks, Math.Max(0, budgetMs), outer);
    }

    /// <summary>
    /// 把**实测**的非工作等待从判据里扣掉（只增不减），返回本作用域（就地修正）。
    /// <para>语义：这不是「把预算加长」，而是「把等待从工作时间里划走」。
    /// 判据比较的是 <c>wall − compensated</c>，因此扣减对**已经过期**的作用域同样有效 ——
    /// 过期判定必须先扣完再读；拒绝在过期后扣减，等于让唯一的追补路径在唯一需要它的时刻失效。</para>
    /// <para>约束（不可放宽）：① 调用方必须传入**实测**毫秒（宿主实测的封送等待），不许估算或常量；
    /// ② 扣减总量 ≤ 已经流逝的墙钟（追补不能造出时间，也不能把 work 扣成负数）；
    /// ③ 预算未启用（0/负）时不扣减。</para>
    /// </summary>
    public DeadlineScope Extend(int measuredMs)
    {
        if (measuredMs <= 0 || !IsActive) return this;

        var elapsedTicks = Stopwatch.GetTimestamp() - _startTicks;
        var outstandingTicks = elapsedTicks - Interlocked.Read(ref _compensatedTicks);
        if (outstandingTicks <= 0) return this;

        var addTicks = Math.Min(measuredMs * (Stopwatch.Frequency / 1000L), outstandingTicks);
        if (addTicks <= 0) return this;

        Interlocked.Add(ref _compensatedTicks, addTicks);
        return this;
    }

    /// <summary>越界证据的唯一出口：**因超预算结束**恰好报一次（取消归因不算超预算证据，也未越界则不报）。</summary>
    public void Dispose()
    {
        if (!IsActive) return;
        if (Interlocked.Exchange(ref _reported, 1) != 0) return;

        // 取消导致的结束不是超预算证据：既与调用方的 canceled:* 归因分列，也避免
        // 车道 CancelAfter 的取消粒度（工作 ≈ 预算 + 计时器抖动）在每次超时刷出一条 overrun≈0 的假证据。
        if (Canceled) return;

        // 单次取钟：观测内的 wall/work/overrun 必须自洽（overrun = work − budget），
        // 否则读者无法用一行日志复算判据。
        var wallTicks = Stopwatch.GetTimestamp() - _startTicks;
        var compensatedTicks = Interlocked.Read(ref _compensatedTicks);
        var workTicks = Math.Max(0L, wallTicks - compensatedTicks);
        var overTicks = workTicks - _budgetTicks;
        if (overTicks <= 0) return;

        DeadlineAudit.Record(new DeadlineObservation(
            Phase,
            _budgetMs,
            TicksToMs(wallTicks),
            TicksToMs(workTicks),
            TicksToMs(overTicks),
            TicksToMs(compensatedTicks),
            Environment.CurrentManagedThreadId,
            DateTime.UtcNow.Ticks));
    }

    private long WorkTicks
    {
        get
        {
            var work = Stopwatch.GetTimestamp() - _startTicks - Interlocked.Read(ref _compensatedTicks);
            return work <= 0 ? 0 : work;
        }
    }

    private static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
