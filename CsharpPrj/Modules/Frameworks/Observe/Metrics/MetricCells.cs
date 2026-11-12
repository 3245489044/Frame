namespace Modules.Observe.Metrics;

/// <summary>
/// 指标单元：按槽位下标直接访问，无字典、无反射。
/// <para>数组按 <see cref="MetricCatalog.Capacity"/> 一次预分配，运行期不扩容、不分配；
/// 槽位登记只在装配期、采集开始前发生，登记时一次性建好该槽位的直方图单元。</para>
/// <para>并发边界：采集侧（Add/Set/Record/读取）无锁；槽位登记由 <see cref="MetricCatalog.Register"/> 持锁串行，
/// 且登记写 <c>_histograms</c> 先于 <see cref="MetricCatalog.Count"/> 推进，读侧以 Count 为界 ⇒ 不存在「边扩边读」窗口。</para>
/// <para>Counter 用 Interlocked（跨线程累加）；Gauge 单写者更新 last/min/max；Histogram 逐指标一份 log2 桶。</para>
/// </summary>
internal sealed class MetricCells
{
    private readonly long[] _counters = new long[MetricCatalog.Capacity];
    private readonly long[] _gaugeLast = new long[MetricCatalog.Capacity];
    private readonly long[] _gaugeMin = new long[MetricCatalog.Capacity];
    private readonly long[] _gaugeMax = new long[MetricCatalog.Capacity];
    private readonly MetricHistogram?[] _histograms = new MetricHistogram?[MetricCatalog.Capacity];

    internal MetricCells()
    {
        int count = MetricCatalog.Count;
        for (int i = 0; i < count; i++)
        {
            if (MetricCatalog.KindOf((MetricId)i) == MetricKind.Histogram)
                _histograms[i] = new MetricHistogram();
        }
    }

    /// <summary>槽位登记时建好直方图单元（装配期、登记锁内调用；此刻该下标没有读者）。</summary>
    internal void Attach(MetricId id, MetricKind kind)
    {
        if (kind == MetricKind.Histogram)
            _histograms[(int)id] = new MetricHistogram();
    }

    internal void Add(MetricId id, long value) =>
        Interlocked.Add(ref _counters[(int)id], value);

    internal void Set(MetricId id, long value)
    {
        int index = (int)id;
        Volatile.Write(ref _gaugeLast[index], value);
        if (Volatile.Read(ref _gaugeMin[index]) == 0 || value < Volatile.Read(ref _gaugeMin[index]))
            Volatile.Write(ref _gaugeMin[index], value);
        if (value > Volatile.Read(ref _gaugeMax[index]))
            Volatile.Write(ref _gaugeMax[index], value);
    }

    internal void Record(MetricId id, long ticks) => _histograms[(int)id]?.Record(ticks);

    internal long CounterOf(MetricId id) => Volatile.Read(ref _counters[(int)id]);

    internal (long Last, long Min, long Max) GaugeOf(MetricId id)
    {
        int index = (int)id;
        return (Volatile.Read(ref _gaugeLast[index]),
                Volatile.Read(ref _gaugeMin[index]),
                Volatile.Read(ref _gaugeMax[index]));
    }

    internal MetricHistogram? HistogramOf(MetricId id) => _histograms[(int)id];

    internal void Reset()
    {
        Array.Clear(_counters, 0, _counters.Length);
        Array.Clear(_gaugeLast, 0, _gaugeLast.Length);
        Array.Clear(_gaugeMin, 0, _gaugeMin.Length);
        Array.Clear(_gaugeMax, 0, _gaugeMax.Length);
        for (int i = 0; i < _histograms.Length; i++)
            _histograms[i]?.Reset();
    }
}
