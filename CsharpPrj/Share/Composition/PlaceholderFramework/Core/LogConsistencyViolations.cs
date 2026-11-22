#nullable enable

using System.Collections.Concurrent;
using System.Text;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 日志载荷一致性台账（计数合同/字段口径），与三类「消息契约违例」分开：
/// <para>
/// 三类契约违例回答“模板与调用点是否对得上”；本账回答“同一条消息内部的计数与明细是否自洽”
/// （如 <c>warningCount=3</c> 却枚举 4 项）。合在一起会让“缺模板”与“计数错”共享同一计数，
/// 无法判断该修模板还是修计数。
/// </para>
/// </summary>
public static class LogConsistencyViolations
{
    /// <summary>稳定判红锚。</summary>
    public const string Marker = "log-consistency.violation";

    private static readonly ConcurrentDictionary<string, int> Rows = new(StringComparer.Ordinal);
    private static int _total;
    private static int _lastFlushed;
    private static System.Threading.Timer? _summaryTimer;
    private static int _summaryScheduled;

    public static int Total => Volatile.Read(ref _total);
    public static int Count => Rows.Count;

    public static int Register(string kind, string msgId, string detail, string keyPrefix)
    {
        var key = $"{kind}|{keyPrefix}|{msgId}|{detail}";
        var occurrences = Rows.AddOrUpdate(key, 1, static (_, current) => current + 1);
        Interlocked.Increment(ref _total);
        ScheduleSummary();
        return occurrences;
    }

    public static IReadOnlyList<string> Snapshot()
        => Rows.Keys.OrderBy(static key => key, StringComparer.Ordinal).ToArray();

    /// <summary>把累计一致性违例作为一条 WARN 输出（启动末尾/进程退出；空账不输出）。</summary>
    public static void FlushSummary()
    {
        var total = Total;
        if (total == 0 || total == Volatile.Read(ref _lastFlushed)) return;
        Interlocked.Exchange(ref _lastFlushed, total);

        var builder = new StringBuilder();
        builder.Append('[').Append(Marker).Append("] summary: keys=")
            .Append(Count).Append(", occurrences=").Append(Total);

        var samples = Snapshot().Take(8).ToArray();
        if (samples.Length > 0)
        {
            builder.Append(", samples=[").Append(string.Join("; ", samples)).Append(']');
        }

        LogRepository.Write("WARN", "System", "LogConsistency", builder.ToString(), msgId: null,
            collapseKey: $"{Marker}|summary");
    }

    public static void Reset()
    {
        Rows.Clear();
        Interlocked.Exchange(ref _total, 0);
        Interlocked.Exchange(ref _lastFlushed, 0);
        Interlocked.Exchange(ref _summaryScheduled, 0);
        _summaryTimer?.Dispose();
        _summaryTimer = null;
    }

    private static void ScheduleSummary()
    {
        if (Interlocked.Exchange(ref _summaryScheduled, 1) == 1)
        {
            _summaryTimer?.Change(5000, Timeout.Infinite);
            return;
        }

        _summaryTimer = new System.Threading.Timer(_ => FlushSummary(), null, 5000, Timeout.Infinite);
        AppDomain.CurrentDomain.ProcessExit += static (_, _) => FlushSummary();
    }
}
