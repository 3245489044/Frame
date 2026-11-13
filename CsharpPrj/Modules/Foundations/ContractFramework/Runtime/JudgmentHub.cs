namespace ContractFramework.Runtime;

/// <summary>判据接收端口（把裁决落到账本/日志/取证的唯一装配点）。</summary>
public interface IJudgmentSink
{
    /// <summary>接收一条判据事实。</summary>
    void Publish(JudgmentFact fact);
}

/// <summary>
/// 判据裁决接入点（进程级）：所有探针/遥测/等待上界的裁决经此统一分发。
/// <para>为什么必须有：判据此前"能观测、不能入账"——命令卡死只打 15s/30s 文本、UI 探针在失活时静默、
/// 预算到点只取消管线；根因是没有任何一个口能把「违例/不可判定」交给失败账与 halt。
/// 本类只分发（<see cref="IJudgmentSink"/>），账本映射由装配方实现（不把领域语义塞进框架）。</para>
/// <para>无接收端口时 <see cref="Unrouted"/> 递增；接收端口异常被隔离并计入 <see cref="SinkErrors"/>。</para>
/// </summary>
public static class JudgmentHub
{
    /// <summary>证据环容量（有界；只影响回看深度）。</summary>
    public const int RecentCapacity = 64;

    private static readonly object Gate = new();
    private static readonly List<IJudgmentSink> Sinks = new();
    private static readonly Queue<JudgmentFact> Recent = new();
    private static long _published;
    private static long _blocked;
    private static long _unrouted;
    private static long _sinkErrors;

    /// <summary>已分发判据数。</summary>
    public static long Published => Interlocked.Read(ref _published);

    /// <summary>其中"不放行"（False / ⊥ / 不适用）的条数。</summary>
    public static long Blocked => Interlocked.Read(ref _blocked);

    /// <summary>无接收端口而被记录的判据数（判据：装配完成后应恒为 0 增长）。</summary>
    public static long Unrouted => Interlocked.Read(ref _unrouted);

    /// <summary>接收端口抛异常的次数（判据：正常负载下 = 0）。</summary>
    public static long SinkErrors => Interlocked.Read(ref _sinkErrors);

    /// <summary>已装配的接收端口数（判据：装配完成后 ≥ 1；0 即有裁决必然悬空）。</summary>
    public static int SinkCount
    {
        get { lock (Gate) return Sinks.Count; }
    }

    /// <summary>最近判据快照（追加序，容量 <see cref="RecentCapacity"/>）。</summary>
    public static IReadOnlyList<JudgmentFact> RecentFacts
    {
        get { lock (Gate) return Recent.ToArray(); }
    }

    /// <summary>装配接收端口；返回可撤销句柄。</summary>
    public static IDisposable Subscribe(IJudgmentSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (Gate) Sinks.Add(sink);
        return new Subscription(sink);
    }

    /// <summary>分发一条判据；返回是否至少有一个接收端口成功接收。</summary>
    public static bool Publish(JudgmentFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);

        IJudgmentSink[] targets;
        lock (Gate)
        {
            Recent.Enqueue(fact);
            while (Recent.Count > RecentCapacity) Recent.Dequeue();
            targets = Sinks.ToArray();
        }

        Interlocked.Increment(ref _published);
        if (fact.Blocked) Interlocked.Increment(ref _blocked);

        if (targets.Length == 0)
        {
            // 无接收端口 = 裁决悬空：可观测但仍不丢事实（证据环保留，供事后对账）。
            Interlocked.Increment(ref _unrouted);
            return false;
        }

        var delivered = 0;
        foreach (var sink in targets)
        {
            try
            {
                sink.Publish(fact);
                delivered++;
            }
            catch
            {
                // 单个接收端口故障不得反向阻断裁决链（故障计入 SinkErrors）。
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
        Interlocked.Exchange(ref _blocked, 0);
        Interlocked.Exchange(ref _unrouted, 0);
        Interlocked.Exchange(ref _sinkErrors, 0);
    }

    private sealed class Subscription : IDisposable
    {
        private IJudgmentSink? _sink;

        public Subscription(IJudgmentSink sink) => _sink = sink;

        public void Dispose()
        {
            var sink = Interlocked.Exchange(ref _sink, null);
            if (sink is null) return;
            lock (Gate) Sinks.Remove(sink);
        }
    }
}
