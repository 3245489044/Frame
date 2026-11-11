using System;
using System.Collections.Generic;
using Modules.Observe.Metrics;
using Share.Observe.Probing;

namespace Strategy.Observability.Probing;

/// <summary>
/// 帧探针适配：把 <see cref="MetricSnapshot"/>（帧内计数/水位/直方图）转成统一探针观测。
/// <para>只读快照，不改采集；指标仍由 <see cref="MetricSession"/> 的固定表产出，探针不扩张指标枚举。</para>
/// <para>覆盖度：<paramref name="expected"/> 里的每个指标声明期望 <c>&lt;name&gt;.p50</c>（该阶段真的跑过才有样本），
/// 缺任一 ⇒ <see cref="ProbeVerdict.Partial"/>，不会因为「别的指标有数」而判 Passed。</para>
/// </summary>
public static class MetricSnapshotProbe
{
    /// <summary>独立跑一次：快照为 null ⇒ TargetMissing；零观测 ⇒ 自动 NoData。</summary>
    /// <param name="probeId">探针标识（跨运行可比）。</param>
    /// <param name="snapshot">指标快照（<see cref="MetricSession.Capture"/> 的产出）。</param>
    /// <param name="expected">期望真的产出样本的指标（覆盖度判据；null/空 = 不声明）。</param>
    /// <param name="enabled">探针开关；false ⇒ Disabled，不读快照。</param>
    public static ProbeRunResult Run(
        string probeId,
        MetricSnapshot? snapshot,
        IEnumerable<MetricId>? expected = null,
        bool enabled = true)
    {
        using var run = ProbeRun.Begin(
            probeId,
            new ProbeTarget("metric-snapshot", snapshot?.Schema ?? "none"),
            enabled);
        if (expected is not null)
        {
            foreach (var id in expected) run.Expect(MetricCatalog.NameOf(id) + ".p50");
        }

        try
        {
            Apply(run, snapshot);
        }
        catch (Exception ex)
        {
            run.Fail(ProbeFailureReason.Exception, ex.GetType().Name);
        }

        return run.Complete();
    }

    /// <summary>把快照写进既有运行（组合式；调用方自己负责 Begin/Expect/Complete）。</summary>
    public static void Apply(ProbeRun run, MetricSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            run.TargetMissing("metric-snapshot-null");
            return;
        }

        var source = "metric:" + snapshot.Schema;
        run.Observe("frames", ProbeObservationKind.Gauge, snapshot.Frames, "frames", source);

        foreach (var counter in snapshot.Counters)
        {
            if (counter.Value == 0) continue;
            run.Observe(counter.Name, ProbeObservationKind.Counter, counter.Value, "count", source);
        }

        foreach (var gauge in snapshot.Gauges)
            ApplyGauge(run, gauge.Name, gauge.Last, gauge.Min, gauge.Max, source);

        foreach (var histogram in snapshot.Histograms)
            ApplyHistogram(run, histogram, source);
    }

    private static void ApplyGauge(ProbeRun run, string name, long last, long min, long max, string source)
    {
        run.Observe(name + ".last", ProbeObservationKind.Gauge, last, "value", source);
        if (min == 0 && max == 0) return;
        run.Observe(name + ".min", ProbeObservationKind.Gauge, min, "value", source);
        run.Observe(name + ".max", ProbeObservationKind.Gauge, max, "value", source);
    }

    private static void ApplyHistogram(ProbeRun run, HistogramSample histogram, string source)
    {
        // 样本数总是输出（0 也是事实）；分位只在真的有样本时输出，供覆盖度判别「这一阶段跑没跑」。
        run.Observe(histogram.Name + ".count", ProbeObservationKind.Counter, histogram.Count, "count", source);
        if (histogram.Count == 0) return;
        run.Observe(histogram.Name + ".p50", ProbeObservationKind.Sample, histogram.P50Ms, "ms", source);
        run.Observe(histogram.Name + ".p95", ProbeObservationKind.Sample, histogram.P95Ms, "ms", source);
        run.Observe(histogram.Name + ".p99", ProbeObservationKind.Sample, histogram.P99Ms, "ms", source);
        run.Observe(histogram.Name + ".max", ProbeObservationKind.Sample, histogram.MaxMs, "ms", source);
    }
}
