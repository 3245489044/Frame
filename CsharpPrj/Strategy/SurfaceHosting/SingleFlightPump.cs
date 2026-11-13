#nullable enable

using System.Threading;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 事件驱动踢拍的**单飞合并器**（唯一实现）：请求计数 + 「同一时刻最多一拍在飞」+ 尾随补拍。
/// <para>零载体类型（只有 CAS 与计数）：投递到哪条车道/消息泵、一拍怎么执行，全部由调用方注入，
/// 因此本类可被任何宿主复用，且不含任何窗口/控件/计时器类型。</para>
/// <para>不变量（可复算，<c>SEP.JudgmentCarrierStructural</c>）：<see cref="Served"/> 只随
/// <see cref="MarkServed"/> 推进；被在飞拍挡回的请求走 <see cref="NoteSkipped"/>，**不推进**已服务序号
/// ——否则未消费的脏集会被记成「已服务」，最后一次指针位置会等到下一个表拍才生效（E-05）。</para>
/// <para>账本唯一（<c>DimensionReductionGate</c> |L|=1）：requested/served/skipped/executed 只有本类写。</para>
/// </summary>
public sealed class SingleFlightPump
{
    private int _inFlight;
    private long _requested;
    private long _served;
    private long _generation;

    private static long _skipped;
    private static long _executed;

    /// <summary>累计被在飞拍挡回的次数（进程级；这些拍不推进已服务序号）。</summary>
    public static long SkippedTotal => Interlocked.Read(ref _skipped);

    /// <summary>累计真正执行完的拍数（进程级；判据：<see cref="Served"/> 只随本数推进）。</summary>
    public static long ExecutedTotal => Interlocked.Read(ref _executed);

    /// <summary>累计请求数（本实例）。</summary>
    public long Requested => Interlocked.Read(ref _requested);

    /// <summary>已服务到的请求序号（本实例）。</summary>
    public long Served => Interlocked.Read(ref _served);

    /// <summary>当前应追到的请求序号（= 最近一次请求的快照）。</summary>
    public long Target => Interlocked.Read(ref _requested);

    /// <summary>是否还有未服务的请求。</summary>
    public bool HasPending => Interlocked.Read(ref _requested) != Interlocked.Read(ref _served);

    /// <summary>
    /// 记一次请求；返回 true ⇒ 调用方取得本次**在飞权**（必须最终 <see cref="Release"/> 或执行到尾）。
    /// <para>返回 false ⇒ 已有拍在飞：本次请求只累加，由在飞拍退出时的 <see cref="Release"/> 追补。</para>
    /// </summary>
    public bool Request()
    {
        Interlocked.Increment(ref _requested);
        return Interlocked.CompareExchange(ref _inFlight, 1, 0) == 0;
    }

    /// <summary>取下一个执行代际（车道票据用；单调递增）。</summary>
    public long NextGeneration() => Interlocked.Increment(ref _generation);

    /// <summary>本拍被在飞拍的重入闸挡回：记账，**不推进**已服务序号（脏集仍归那一拍消费）。</summary>
    public void NoteSkipped() => Interlocked.Increment(ref _skipped);

    /// <summary>本拍真正执行完：把已服务序号推进到 <paramref name="target"/>。</summary>
    /// <param name="target">执行开始前读到的 <see cref="Target"/>（不得用执行后的新值）。</param>
    public void MarkServed(long target)
    {
        Interlocked.Exchange(ref _served, target);
        Interlocked.Increment(ref _executed);
    }

    /// <summary>车道拒绝/超时（工作体未跑）：只复位在飞标志，由调用方决定是否换路径重投。</summary>
    public void AbandonFlight() => Interlocked.Exchange(ref _inFlight, 0);

    /// <summary>
    /// 退出本次在飞：复位标志；若退出瞬间仍有未服务请求，则**重新取得在飞权**并返回 true（调用方须再跑一拍）。
    /// <para>返回 false ⇒ 队列已清空（或已被别人接手），调用方直接结束。</para>
    /// </summary>
    public bool Release()
    {
        Interlocked.Exchange(ref _inFlight, 0);
        if (!HasPending) return false;
        return Interlocked.CompareExchange(ref _inFlight, 1, 0) == 0;
    }
}
