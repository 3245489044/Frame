using System;
using System.Threading;

namespace Operation.DataStoreDriven.Sqlite;

/// <summary>
/// 任务池读面诊断（唯一计数点）：坏行不再静默跳过，计数 + 原因 + 订阅出口可见。
/// <para>纪律：判据载体 = 计数/原因（结构事实），不含执行者叙述；宿主可订阅 <see cref="UnreadableRow"/> 落日志。</para>
/// </summary>
public static class TaskPoolReadDiagnostics
{
    private static long _unreadable;
    private static string? _lastReason;

    /// <summary>累计不可读行数（进程内）。</summary>
    public static long UnreadableRows => Interlocked.Read(ref _unreadable);

    /// <summary>最近一次不可读原因（空 = 从未发生）。</summary>
    public static string? LastReason => Volatile.Read(ref _lastReason);

    /// <summary>不可读行事件（宿主可订阅落日志；无订阅不影响计数）。</summary>
    public static event Action<string>? UnreadableRow;

    /// <summary>记一次不可读（原因受控词：doc-empty / doc-unreadable）。</summary>
    internal static void Report(string reason)
    {
        Interlocked.Increment(ref _unreadable);
        Volatile.Write(ref _lastReason, reason);
        UnreadableRow?.Invoke(reason);
    }

    /// <summary>清零（测试/诊断用；生产路径不调用）。</summary>
    public static void Reset()
    {
        Interlocked.Exchange(ref _unreadable, 0);
        Volatile.Write(ref _lastReason, null);
    }
}
