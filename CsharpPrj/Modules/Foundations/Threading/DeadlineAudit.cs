using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace Modules.Threading;

/// <summary>
/// 越界观测汇聚口：Modules.Threading 不引日志库，由宿主注入实现（与 <c>IWorkTraceSink</c> 同一形态）。
/// </summary>
public interface IDeadlineAuditSink
{
    void Write(in DeadlineObservation observation);
}

/// <summary>
/// 预算越界的**唯一出口**：计数与最后一条观测无条件更新（无人订阅也可读），默认经 BCL Trace 落一条日志。
/// <para>默认 sink 是 Trace 而不是空实现：越界证据不允许依赖「宿主是否记得装配」——
/// 未装配时也必须有一条可见记录，装配只改变去向，不改变「有没有」。</para>
/// </summary>
public static class DeadlineAudit
{
    private static readonly object Gate = new();

    private static IDeadlineAuditSink _sink = TraceDeadlineAuditSink.Instance;
    private static long _exceeded;
    private static DeadlineObservation? _last;

    /// <summary>进程内累计越界次数（跨相位总账；分账见 <see cref="Last"/> 的 Phase）。</summary>
    public static long ExceededCount => Interlocked.Read(ref _exceeded);

    /// <summary>最近一次越界观测（从未发生 ⇒ null）。</summary>
    public static DeadlineObservation? Last
    {
        get
        {
            lock (Gate) return _last;
        }
    }

    /// <summary>替换汇聚口（组合根装配一次；传 null ⇒ 恢复默认 Trace）。</summary>
    public static void Attach(IDeadlineAuditSink? sink)
        => Volatile.Write(ref _sink, sink ?? TraceDeadlineAuditSink.Instance);

    internal static void Record(in DeadlineObservation observation)
    {
        Interlocked.Increment(ref _exceeded);
        lock (Gate) _last = observation;
        Volatile.Read(ref _sink).Write(in observation);
    }

    /// <summary>默认汇聚口：一条定宽行（便于日志侧按 <c>deadline.scope.exceeded</c> 检索）。</summary>
    private sealed class TraceDeadlineAuditSink : IDeadlineAuditSink
    {
        public static readonly TraceDeadlineAuditSink Instance = new();

        public void Write(in DeadlineObservation observation)
        {
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"deadline.scope.exceeded phase={observation.Phase} budgetMs={observation.BudgetMs} workMs={observation.WorkMs:F1} overrunMs={observation.OverrunMs:F1} wallMs={observation.WallMs:F1} compensatedMs={observation.CompensatedMs:F1} thread={observation.ThreadId}");
            Trace.WriteLine(line);
        }
    }
}
