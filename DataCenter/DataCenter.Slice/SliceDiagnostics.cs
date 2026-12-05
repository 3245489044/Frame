using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>切片诊断事件（聚合后出口）：首现一条 + 5s 汇总一条，禁逐次刷屏。</summary>
public sealed record SliceDiagnosticEvent(
    string Code,
    string? SourceKey,
    string? CommitId,
    string? ErrorType,
    string? ErrorMessage,
    int Occurrences,
    bool IsSummary,
    DateTimeOffset FirstSeenUtc,
    string? Detail = null);

/// <summary>
/// 切片运行期诊断出口（唯一写者 + 按结构键聚合）。
/// <para>
/// 为什么必须聚合：捕获失败按「每个写动作一次」发生，逐条发射会把一次启动变成数百条同文日志与 artifact
/// （2026-12-04 实测 268 条/4.3s，sha256 全同，无法归因）。聚合键 = code + 源库 + 异常类型 + 归一化消息；
/// 首现即时可见（含 commit 身份），后续只推高计数，周期汇总给总量。
/// </para>
/// <para>
/// 与 <c>PlaceholderFramework.Core.LogContractViolations</c> 的关系（D8 正交登记，不合并）：
/// 输入域不相交（切片捕获失败 vs 日志模板契约违例）、聚合键/阈值/出口不同（诊断事件 vs 契约台账 + AssertClean）、
/// 无共用参数面；合并需把日志框架的依赖链拖进 DataCenter 适配层，属跨所有权改动且引入运行时装载风险。
/// 共同点仅是「首现 + 周期汇总 + 退出钩子」三行调度骨架，按 §0.3 判正交（保留两份，登记 cross-ref）。
/// </para>
/// </summary>
public static class SliceDiagnostics
{
    private const int SummaryIntervalMs = 5000;

    private static readonly ConcurrentDictionary<string, Entry> Rows = new(StringComparer.Ordinal);
    private static readonly object TimerSync = new();
    private static Timer? _timer;
    private static int _scheduled;
    private static int _exitHooked;

    /// <summary>结构化失败事件（宿主/测试可订阅；只在首现与汇总时触发）。</summary>
    public static event Action<SliceDiagnosticEvent>? Reported;

    /// <summary>
    /// 登记一次失败；返回该聚合键的累计次数（1 = 首现，已即时发射）。
    /// </summary>
    public static int Report(string code, Exception? error, string? sourceKey = null, string? commitId = null, string? detail = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var errorType = error?.GetType().Name;
        var message = Normalize(error?.Message);
        var key = string.Concat(code, "|", sourceKey ?? string.Empty, "|", errorType ?? string.Empty, "|", message, "|", detail ?? string.Empty);
        var row = Rows.GetOrAdd(key, _ => new Entry(code, sourceKey, errorType, message, detail));

        int occurrences;
        lock (row.Sync)
        {
            occurrences = ++row.Occurrences;
            if (!string.IsNullOrEmpty(commitId)) row.LastCommitId = commitId;
        }

        if (occurrences == 1)
        {
            Trace.TraceWarning($"[slice.{code}] {errorType}: {message}");
            Reported?.Invoke(row.ToEvent(isSummary: false));
        }

        Schedule();
        return occurrences;
    }

    /// <summary>当前聚合快照（按 code 排序；供测试与退出前自检）。</summary>
    public static IReadOnlyList<SliceDiagnosticEvent> Snapshot()
        => Rows.Values
            .Select(row => row.ToEvent(isSummary: true))
            .OrderBy(row => row.Code, StringComparer.Ordinal)
            .ThenBy(row => row.SourceKey, StringComparer.Ordinal)
            .ToArray();

    /// <summary>周期汇总（计数未变化的行不重复发射；退出前可强制调用）。</summary>
    public static void FlushSummary()
    {
        foreach (var row in Rows.Values)
        {
            if (!row.TryMarkFlushed()) continue;
            Reported?.Invoke(row.ToEvent(isSummary: true));
        }
    }

    /// <summary>清空聚合（仅测试/重置用）。</summary>
    public static void Reset()
    {
        Rows.Clear();
        lock (TimerSync)
        {
            _timer?.Dispose();
            _timer = null;
        }

        Interlocked.Exchange(ref _scheduled, 0);
    }

    private static void Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 1)
        {
            lock (TimerSync) { _timer?.Change(SummaryIntervalMs, Timeout.Infinite); }
            return;
        }

        lock (TimerSync)
        {
            _timer = new Timer(_ => FlushSummary(), null, SummaryIntervalMs, Timeout.Infinite);
        }

        if (Interlocked.Exchange(ref _exitHooked, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => FlushSummary();
        }
    }

    private static string Normalize(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return string.Empty;
        var text = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 200 ? text : text[..200];
    }

    private sealed class Entry
    {
        private int _flushed;

        public Entry(string code, string? sourceKey, string? errorType, string message, string? detail)
        {
            Code = code;
            SourceKey = sourceKey;
            ErrorType = errorType;
            Message = message;
            Detail = detail;
            FirstSeenUtc = DateTimeOffset.UtcNow;
        }

        public string Code { get; }

        public string? SourceKey { get; }

        public string? ErrorType { get; }

        public string Message { get; }

        public string? Detail { get; }

        public DateTimeOffset FirstSeenUtc { get; }

        public readonly object Sync = new();

        public int Occurrences;

        public string? LastCommitId;

        public bool TryMarkFlushed()
        {
            var current = Volatile.Read(ref Occurrences);
            if (current == 0) return false;
            return Interlocked.Exchange(ref _flushed, current) != current;
        }

        public SliceDiagnosticEvent ToEvent(bool isSummary)
            => new(
                Code,
                SourceKey,
                LastCommitId,
                ErrorType,
                Message,
                Volatile.Read(ref Occurrences),
                isSummary,
                FirstSeenUtc,
                Detail);
    }
}


/// <summary>结构化因果：不透明 JSON（原文单源）+ 中性运行坐标（派生投影）。</summary>
public sealed record SliceCause(string? Json, SliceCoordinates? Coordinates);

/// <summary>因果来源端口：由宿主从 ambient 读取（内核不认识任何业务边界语义）。</summary>
public interface ISliceCauseSource
{
    SliceCause? CurrentCause();
}

/// <summary>委托实现：宿主把 ambient（执行作用域事实）投影为不透明 JSON + 中性坐标，框架不认识字段语义。</summary>
public sealed class DelegateSliceCauseSource : ISliceCauseSource
{
    private readonly Func<SliceCause?> _read;

    public DelegateSliceCauseSource(Func<SliceCause?> read)
        => _read = read ?? throw new ArgumentNullException(nameof(read));

    public SliceCause? CurrentCause() => _read();
}

/// <summary>默认实现：无因果（空 cause 可被计数，SL7）。</summary>
public sealed class NullSliceCauseSource : ISliceCauseSource
{
    public static NullSliceCauseSource Instance { get; } = new();

    public SliceCause? CurrentCause() => null;
}
