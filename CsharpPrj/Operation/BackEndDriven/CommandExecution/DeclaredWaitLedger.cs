#nullable enable

using System.Threading;

namespace BackEndDriven.CommandExecution;

/// <summary>
/// 声明内等待（sleep/wait ≥ 阈值）的脚本级汇总账：逐条明细走 Debug 键 <c>Command_Sleep</c>，
/// 脚本结束后由执行端口取走一次并落 <c>Command_Sleep_summary</c>（count/totalMs/maxMs）。
/// <para>为什么放在命令系统侧：等待由 <see cref="SleepSystem"/> 产生，而「脚本结束」在 FileDriven
/// 执行端口；本账只做计数，不决定级别/文案（日志模板仍是单源）。</para>
/// <para>记账口径与明细同源：只统计会落明细行的等待（≥ 阈值），因此 summary.count 恒等于
/// Debug 档 <c>Command_Sleep</c> 行数。</para>
/// </summary>
public static class DeclaredWaitLedger
{
    private static int _count;
    private static long _totalMs;
    private static long _maxMs;

    /// <summary>记一次声明内等待（毫秒）。线程安全；跨线程累加不丢失。</summary>
    public static void Record(int sleepMs)
    {
        if (sleepMs <= 0) return;

        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _totalMs, sleepMs);

        var observed = Interlocked.Read(ref _maxMs);
        while (sleepMs > observed)
        {
            var previous = Interlocked.CompareExchange(ref _maxMs, sleepMs, observed);
            if (previous == observed) break;
            observed = previous;
        }
    }

    /// <summary>取走本轮累计并清零（脚本收口唯一出口；避免同一批等待被两次汇总）。</summary>
    public static (int Count, long TotalMs, long MaxMs) SnapshotAndReset()
    {
        var count = Interlocked.Exchange(ref _count, 0);
        var totalMs = Interlocked.Exchange(ref _totalMs, 0);
        var maxMs = Interlocked.Exchange(ref _maxMs, 0);
        return (count, totalMs, maxMs);
    }
}
