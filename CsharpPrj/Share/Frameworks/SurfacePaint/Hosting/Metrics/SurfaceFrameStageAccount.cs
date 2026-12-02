#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using Modules.Observe.Metrics;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 帧阶段样本账（B0 量测基线）：A–G 各阶段耗时按 10 s 窗口聚合出 p50/p95，并累计拷贝/分配字节。
/// <para>只做观测：所有入口只读环境变量、只写本类窗口，不改任何合成/绘制分支。
/// 采样设施复用 <see cref="MetricSampleWindow"/>（精确分位，已有设施，不另造统计器）。</para>
/// <para>并发：合成线程与 UI 线程都会写入，读写一律经 <see cref="Gate"/>；窗口容量固定，满后丢弃多余样本。</para>
/// </summary>
public static class SurfaceFrameStageAccount
{
    /// <summary>总开关：默认开启；<c>SURFACE_FRAME_STAGE_ACCOUNT=0/false/off</c> 关闭（关闭后各入口为空操作）。</summary>
    public static readonly bool Enabled = ReadSwitch("SURFACE_FRAME_STAGE_ACCOUNT", defaultValue: true);

    /// <summary>逐次合成样本行开关：默认开启；<c>SURFACE_FRAME_SAMPLES=0/false/off</c> 关闭。</summary>
    public static readonly bool SamplesEnabled = ReadSwitch("SURFACE_FRAME_SAMPLES", defaultValue: true);

    /// <summary>单窗口容量：10 s 内最多约 240 拍；4096 覆盖高活动帧与逐卡样本。</summary>
    private const int Capacity = 4096;

    private static readonly object Gate = new();
    private static readonly MetricSampleWindow Interval = new(Capacity);
    private static readonly MetricSampleWindow Compose = new(Capacity);
    private static readonly MetricSampleWindow Ui = new(Capacity);
    private static readonly MetricSampleWindow Backdrop = new(Capacity);
    private static readonly MetricSampleWindow Blur = new(Capacity);
    private static readonly MetricSampleWindow ComposeWindow = new(Capacity);
    private static readonly MetricSampleWindow PresentWindow = new(Capacity);
    private static readonly MetricSampleWindow EmulatedFace = new(Capacity);
    private static readonly MetricSampleWindow Paint = new(Capacity);
    private static readonly MetricSampleWindow Submit = new(Capacity);
    private static readonly MetricSampleWindow Readback = new(Capacity);
    private static readonly MetricSampleWindow CopyMap = new(Capacity);
    private static readonly Dictionary<string, int> DegradeReasons = new(StringComparer.Ordinal);

    private static long _lastDeliveredTick;
    private static long _composeCount;
    private static long _deliveredCount;
    private static long _emulatedFaceCount;
    private static long _blurCalls;
    private static long _blurPixels;
    private static long _paintControls;
    private static long _presentWindows;
    private static long _presentRegions;
    private static long _copyBytesBackdrop;
    private static long _copyBytesCompose;
    private static long _copyBytesPresent;
    private static long _copyBytesEmulated;
    private static long _copyBytesReadback;
    private static long _allocBytes;

    /// <summary>记一次「新鲜交付/上屏」并结算与上一次交付的间隔（T_interval，高精度时基）。</summary>
    public static void RecordDelivered()
    {
        if (!Enabled) return;
        // TickCount64 在 Windows 上粒度约 15.6 ms，量 60 Hz 帧间隔会量化成 1~2 档；改用 Stopwatch 时基。
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (Gate)
        {
            if (_lastDeliveredTick != 0 && now >= _lastDeliveredTick)
            {
                var microseconds = (long)((now - _lastDeliveredTick) * 1_000_000d
                                          / System.Diagnostics.Stopwatch.Frequency);
                Interval.Record(microseconds);
            }

            _lastDeliveredTick = now;
            _deliveredCount++;
        }
    }

    /// <summary>记一次 Compose 墙钟（T_compose）与本次分配的字节数。</summary>
    public static void RecordCompose(double wallMs, long allocBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            Compose.Record(ToMicros(wallMs));
            _composeCount++;
            _allocBytes += Math.Max(0, allocBytes);
        }
    }

    /// <summary>记一次 UI 线程交付/上屏耗时（T_ui）。</summary>
    public static void RecordUi(double ms)
    {
        if (!Enabled) return;
        lock (Gate) Ui.Record(ToMicros(ms));
    }

    /// <summary>A：记一次背板驱动（总耗时、拷贝/分配字节）。</summary>
    public static void RecordBackdrop(double totalMs, long copyBytes, long allocBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            Backdrop.Record(ToMicros(totalMs));
            _copyBytesBackdrop += Math.Max(0, copyBytes);
            _allocBytes += Math.Max(0, allocBytes);
        }
    }

    /// <summary>B：记一次模糊（CPU 路径 / 模拟面共享同一口径）。</summary>
    public static void RecordBlur(double ms, int pixels)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            Blur.Record(ToMicros(ms));
            _blurCalls++;
            _blurPixels += Math.Max(0, pixels);
        }
    }

    /// <summary>C：记一次整窗合成阶段（页底 + 页场 + 逐卡落笔）。</summary>
    public static void RecordComposeWindow(double ms, long copyBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            ComposeWindow.Record(ToMicros(ms));
            _copyBytesCompose += Math.Max(0, copyBytes);
        }
    }

    /// <summary>D：记一次控件绘制（含快照贴图与模拟面回退）。</summary>
    public static void RecordPaintControl(double ms)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            Paint.Record(ToMicros(ms));
            _paintControls++;
        }
    }

    /// <summary>D/F：记一次模拟面回退（耗时、分配/拷贝字节）。</summary>
    public static void RecordEmulatedFace(double ms, long allocBytes, long copyBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            EmulatedFace.Record(ToMicros(ms));
            _emulatedFaceCount++;
            _allocBytes += Math.Max(0, allocBytes);
            _copyBytesEmulated += Math.Max(0, copyBytes);
        }
    }

    /// <summary>E：记一次整窗上屏（blit 耗时与字节）。</summary>
    public static void RecordPresentWindow(double ms, long copyBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            PresentWindow.Record(ToMicros(ms));
            _presentWindows++;
            _copyBytesPresent += Math.Max(0, copyBytes);
        }
    }

    /// <summary>E：记一次逐控件区域上屏（blit 耗时与字节）。</summary>
    public static void RecordPresentRegion(double ms, long copyBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            _presentRegions++;
            _copyBytesPresent += Math.Max(0, copyBytes);
        }
    }

    /// <summary>F：记一条降级原因（按原因计数，窗口结束后清零）。</summary>
    public static void RecordDegradation(string? reason, int count = 1)
    {
        if (!Enabled || string.IsNullOrEmpty(reason) || count <= 0) return;
        lock (Gate)
        {
            DegradeReasons[reason] = (DegradeReasons.TryGetValue(reason, out var current) ? current : 0) + count;
        }
    }

    /// <summary>G：记一次跨边界提交（引擎端口调用墙钟）。</summary>
    public static void RecordSubmit(double ms)
    {
        if (!Enabled) return;
        lock (Gate) Submit.Record(ToMicros(ms));
    }

    /// <summary>G：记一次回读（响应解析 + 像素可见性判定）。</summary>
    public static void RecordReadback(double ms)
    {
        if (!Enabled) return;
        lock (Gate) Readback.Record(ToMicros(ms));
    }

    /// <summary>G：记一次像素拷贝/映射。</summary>
    public static void RecordCopyMap(double ms, long copyBytes)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            CopyMap.Record(ToMicros(ms));
            _copyBytesReadback += Math.Max(0, copyBytes);
        }
    }

    /// <summary>G/E：只累计回读像素字节（批量路径逐卡拷贝不产生独立可配对的耗时样本）。</summary>
    public static void RecordCopyBytes(long copyBytes)
    {
        if (!Enabled) return;
        lock (Gate) _copyBytesReadback += Math.Max(0, copyBytes);
    }

    /// <summary>
    /// 取出当前窗口的聚合结果并清零窗口（交付账）；无样本时各分位为 null。
    /// <para>不重置「上一次交付时刻」：跨窗口窗口边界的首个间隔仍需与上一窗口末次交付对齐。</para>
    /// </summary>
    public static SurfaceFrameStageSnapshot Drain()
    {
        lock (Gate)
        {
            var snapshot = new SurfaceFrameStageSnapshot
            {
                P50IntervalMs = P50(Interval),
                P95IntervalMs = P95(Interval),
                P50ComposeMs = P50(Compose),
                P95ComposeMs = P95(Compose),
                P50UiMs = P50(Ui),
                P95UiMs = P95(Ui),
                P50BackdropMs = P50(Backdrop),
                P95BackdropMs = P95(Backdrop),
                P50BlurMs = P50(Blur),
                P95BlurMs = P95(Blur),
                P50ComposeWindowMs = P50(ComposeWindow),
                P95ComposeWindowMs = P95(ComposeWindow),
                P50PresentWindowMs = P50(PresentWindow),
                P95PresentWindowMs = P95(PresentWindow),
                P50EmulatedFaceMs = P50(EmulatedFace),
                P95EmulatedFaceMs = P95(EmulatedFace),
                P50PaintMs = P50(Paint),
                P95PaintMs = P95(Paint),
                P50SubmitMs = P50(Submit),
                P95SubmitMs = P95(Submit),
                P50ReadbackMs = P50(Readback),
                P95ReadbackMs = P95(Readback),
                P50CopyMapMs = P50(CopyMap),
                P95CopyMapMs = P95(CopyMap),
                CopyBytesBackdrop = _copyBytesBackdrop,
                CopyBytesCompose = _copyBytesCompose,
                CopyBytesPresent = _copyBytesPresent,
                CopyBytesEmulated = _copyBytesEmulated,
                CopyBytesReadback = _copyBytesReadback,
                AllocBytes = _allocBytes,
                ComposeCount = _composeCount,
                DeliveredCount = _deliveredCount,
                EmulatedFaceCount = _emulatedFaceCount,
                BlurCalls = _blurCalls,
                BlurPixels = _blurPixels,
                PaintControls = _paintControls,
                PresentWindows = _presentWindows,
                PresentRegions = _presentRegions,
                DegradeReasons = RenderDegradeReasons(),
            };

            Reset();
            return snapshot;
        }
    }

    private static void Reset()
    {
        Interval.Reset();
        Compose.Reset();
        Ui.Reset();
        Backdrop.Reset();
        Blur.Reset();
        ComposeWindow.Reset();
        PresentWindow.Reset();
        EmulatedFace.Reset();
        Paint.Reset();
        Submit.Reset();
        Readback.Reset();
        CopyMap.Reset();
        DegradeReasons.Clear();
        _composeCount = 0;
        _deliveredCount = 0;
        _emulatedFaceCount = 0;
        _blurCalls = 0;
        _blurPixels = 0;
        _paintControls = 0;
        _presentWindows = 0;
        _presentRegions = 0;
        _copyBytesBackdrop = 0;
        _copyBytesCompose = 0;
        _copyBytesPresent = 0;
        _copyBytesEmulated = 0;
        _copyBytesReadback = 0;
        _allocBytes = 0;
    }

    private static double? P50(MetricSampleWindow window) => Percentile(window, 0.50);

    private static double? P95(MetricSampleWindow window) => Percentile(window, 0.95);

    private static double? Percentile(MetricSampleWindow window, double percentile)
    {
        if (window.Count == 0) return null;
        return Math.Round(window.Percentile(percentile) / 1000d, 2);
    }

    private static string RenderDegradeReasons()
    {
        if (DegradeReasons.Count == 0) return "-";
        var builder = new StringBuilder();
        foreach (var pair in DegradeReasons)
        {
            if (builder.Length > 0) builder.Append(';');
            builder.Append(pair.Key).Append(':').Append(pair.Value.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static long ToMicros(double milliseconds)
        => (long)Math.Round(Math.Max(0d, milliseconds) * 1000d);

    private static bool ReadSwitch(string name, bool defaultValue)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (raw is null) return defaultValue;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>一次 10 s 窗口的帧阶段聚合（日志载荷唯一形态；null = 本窗口无该阶段样本）。</summary>
public sealed class SurfaceFrameStageSnapshot
{
    public double? P50IntervalMs { get; init; }
    public double? P95IntervalMs { get; init; }
    public double? P50ComposeMs { get; init; }
    public double? P95ComposeMs { get; init; }
    public double? P50UiMs { get; init; }
    public double? P95UiMs { get; init; }
    public double? P50BackdropMs { get; init; }
    public double? P95BackdropMs { get; init; }
    public double? P50BlurMs { get; init; }
    public double? P95BlurMs { get; init; }
    public double? P50ComposeWindowMs { get; init; }
    public double? P95ComposeWindowMs { get; init; }
    public double? P50PresentWindowMs { get; init; }
    public double? P95PresentWindowMs { get; init; }
    public double? P50EmulatedFaceMs { get; init; }
    public double? P95EmulatedFaceMs { get; init; }
    public double? P50PaintMs { get; init; }
    public double? P95PaintMs { get; init; }
    public double? P50SubmitMs { get; init; }
    public double? P95SubmitMs { get; init; }
    public double? P50ReadbackMs { get; init; }
    public double? P95ReadbackMs { get; init; }
    public double? P50CopyMapMs { get; init; }
    public double? P95CopyMapMs { get; init; }
    public long CopyBytesBackdrop { get; init; }
    public long CopyBytesCompose { get; init; }
    public long CopyBytesPresent { get; init; }
    public long CopyBytesEmulated { get; init; }
    public long CopyBytesReadback { get; init; }
    public long AllocBytes { get; init; }
    public long ComposeCount { get; init; }
    public long DeliveredCount { get; init; }
    public long EmulatedFaceCount { get; init; }
    public long BlurCalls { get; init; }
    public long BlurPixels { get; init; }
    public long PaintControls { get; init; }
    public long PresentWindows { get; init; }
    public long PresentRegions { get; init; }
    public string DegradeReasons { get; init; } = "-";
}
