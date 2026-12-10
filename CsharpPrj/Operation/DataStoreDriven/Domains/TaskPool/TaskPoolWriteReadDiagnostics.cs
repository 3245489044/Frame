using System;
using System.Threading;

namespace Operation.DataStoreDriven.Sqlite;

/// <summary>
/// 任务池写后读自证诊断（唯一计数点）：写面成功而读面不可见时不阻断写入，
/// 计数 + 原因 + 订阅出口可见（shadow 档；判据载体 = 计数/原因，不含执行者叙述）。
/// <para>翻 enforce（阻断）须由装配显式开启，不在本类内隐式决定。</para>
/// </summary>
public static class TaskPoolWriteReadDiagnostics
{
    private static long _divergences;
    private static string? _lastReason;
    private static string? _lastWriteFace;

    /// <summary>累计写读分叉次数（进程内）。</summary>
    public static long Divergences => Interlocked.Read(ref _divergences);

    /// <summary>最近一次分叉原因（空 = 从未发生）。</summary>
    public static string? LastReason => Volatile.Read(ref _lastReason);

    /// <summary>最近一次分叉的写面。</summary>
    public static string? LastWriteFace => Volatile.Read(ref _lastWriteFace);

    /// <summary>分叉事件（宿主可订阅落日志；无订阅不影响计数）。</summary>
    public static event Action<string, string>? Diverged;

    /// <summary>记一次分叉（原因受控词：write-read-face-diverged / presence.*）。</summary>
    public static void Report(string reason, string writeFace)
    {
        Interlocked.Increment(ref _divergences);
        Volatile.Write(ref _lastReason, reason);
        Volatile.Write(ref _lastWriteFace, writeFace);
        Diverged?.Invoke(reason, writeFace);
    }

    /// <summary>清零（测试/诊断用；生产路径不调用）。</summary>
    public static void Reset()
    {
        Interlocked.Exchange(ref _divergences, 0);
        Volatile.Write(ref _lastReason, null);
        Volatile.Write(ref _lastWriteFace, null);
    }
}
