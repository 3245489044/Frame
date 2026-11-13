namespace ContractFramework.Diagnostics;

/// <summary>诊断接收端口（唯一落盘实现由宿主装配：本框架只发形状，不引日志程序集）。</summary>
public interface IDiagnosticSink
{
    /// <summary>接收一条结构化上报。</summary>
    void Publish(in DiagnosticReport report);
}

/// <summary>
/// 结构化诊断分发口（进程级）：把上报分发给已装配的接收端口，并保留最近 N 条证据。
/// <para>无接收端口时 <see cref="Unrouted"/> 递增（"没人接"可见，不静默吞）；
/// 单个接收端口异常被隔离并计入 <see cref="SinkErrors"/>，不阻断其余端口。</para>
/// <para>职责边界：本类不做限频/折叠（那是落盘实现的职责，见 LogEmissionGate），
/// 也不展开字段（证据环存原形状，供事后复算）。</para>
/// </summary>
public static class DiagnosticRouter
{
    /// <summary>证据环容量（有界；只影响回看深度，不丢已分发事实）。</summary>
    public const int RecentCapacity = 64;

    private static readonly object Gate = new();
    private static readonly List<IDiagnosticSink> Sinks = new();
    private static readonly Queue<DiagnosticReport> Recent = new();
    private static long _published;
    private static long _unrouted;
    private static long _sinkErrors;

    /// <summary>已分发上报数。</summary>
    public static long Published => Interlocked.Read(ref _published);

    /// <summary>无接收端口而被记录的上报数（判据：装配完成后应恒为 0 增长）。</summary>
    public static long Unrouted => Interlocked.Read(ref _unrouted);

    /// <summary>接收端口抛异常的次数（判据：正常负载下 = 0）。</summary>
    public static long SinkErrors => Interlocked.Read(ref _sinkErrors);

    /// <summary>已装配的接收端口数（判据：装配完成后 ≥ 1；0 即有上报必然悬空）。</summary>
    public static int SinkCount
    {
        get { lock (Gate) return Sinks.Count; }
    }

    /// <summary>最近上报快照（追加序，容量 <see cref="RecentCapacity"/>）。</summary>
    public static IReadOnlyList<DiagnosticReport> RecentReports
    {
        get { lock (Gate) return Recent.ToArray(); }
    }

    /// <summary>装配接收端口；返回可撤销句柄。</summary>
    public static IDisposable Subscribe(IDiagnosticSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (Gate) Sinks.Add(sink);
        return new Subscription(sink);
    }

    /// <summary>分发一条上报；返回是否至少有一个接收端口成功接收。</summary>
    public static bool Publish(in DiagnosticReport report)
    {
        report.Validate();

        IDiagnosticSink[] targets;
        lock (Gate)
        {
            Recent.Enqueue(report);
            while (Recent.Count > RecentCapacity) Recent.Dequeue();
            targets = Sinks.ToArray();
        }

        Interlocked.Increment(ref _published);
        if (targets.Length == 0)
        {
            // 无接收端口 = 上报悬空：计数可查，但事实仍进证据环，避免"没接就没发生"。
            Interlocked.Increment(ref _unrouted);
            return false;
        }

        var delivered = 0;
        foreach (var sink in targets)
        {
            try
            {
                sink.Publish(report);
                delivered++;
            }
            catch
            {
                // 单个接收端口故障不得阻断其余端口（故障本身可见于 SinkErrors）。
                Interlocked.Increment(ref _sinkErrors);
            }
        }

        return delivered > 0;
    }

    /// <summary>清空接收端口、证据环与计数（测试/批次边界）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Sinks.Clear();
            Recent.Clear();
        }

        Interlocked.Exchange(ref _published, 0);
        Interlocked.Exchange(ref _unrouted, 0);
        Interlocked.Exchange(ref _sinkErrors, 0);
    }

    private sealed class Subscription : IDisposable
    {
        private IDiagnosticSink? _sink;

        public Subscription(IDiagnosticSink sink) => _sink = sink;

        public void Dispose()
        {
            var sink = Interlocked.Exchange(ref _sink, null);
            if (sink is null) return;
            lock (Gate) Sinks.Remove(sink);
        }
    }
}
