#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Modules.Observe.Metrics;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 帧阶段样本账（B0 量测基线）：A–G 各阶段耗时按窗口聚合出 p50/p95，并累计拷贝/分配字节。
/// <para>只做观测：所有入口只读环境变量、只写本窗口账，不改任何合成/绘制分支。</para>
/// <para><b>按窗口隔离</b>：账本按 <c>windowId</c> 分槽，<see cref="Drain"/> 只取走并清零该窗口的样本与计数，
/// 多窗口并发时不会把先到 10 s 的窗口的账算到别的窗口头上（此前是进程级静态窗口）。</para>
/// <para><b>唯一阶段账</b>：样本设施复用 <see cref="StageTimingLedger"/> 的阶段样本域，
/// 不再自建第二套 <see cref="MetricSampleWindow"/> 分位账；容量与丢弃数由账本统一给出。</para>
/// <para>并发：合成线程与 UI 线程都会写入，读写一律经窗口自己的锁。</para>
/// </summary>
public static class SurfaceFrameStageAccount
{
    /// <summary>总开关：默认开启；<c>SURFACE_FRAME_STAGE_ACCOUNT=0/false/off</c> 关闭（关闭后各入口为空操作）。</summary>
    public static readonly bool Enabled = ReadSwitch("SURFACE_FRAME_STAGE_ACCOUNT", defaultValue: true);

    /// <summary>
    /// 逐次合成样本开关：默认关闭；<c>SURFACE_FRAME_SAMPLES=1/true/on</c> 打开基线采集。
    /// <para>逐次样本已并入 <c>surface.frame.compose.segments</c>（同一条 msgId），本开关只决定
    /// 「每次合成一行」还是「沿用既有的首发/过阈节流」；不再有第二条逐次样本行。</para>
    /// </summary>
    public static readonly bool SamplesEnabled = ReadSwitch("SURFACE_FRAME_SAMPLES", defaultValue: false);

    /// <summary>单窗口容量：10 s 内多阶段高活动采样；4096 覆盖逐卡/逐区域样本。</summary>
    private const int Capacity = 4096;

    // 阶段列名（样本域键；与日志字段一一对应，避免同名不同义）。
    private const string StageInterval = "interval";
    private const string StageCompose = "compose";
    private const string StageUi = "ui";
    private const string StageBackdrop = "backdrop";
    private const string StageBlur = "blur";
    private const string StageComposeWindow = "composeWindow";
    private const string StagePresentWindow = "presentWindow";
    private const string StageEmulatedFace = "emulatedFace";
    private const string StagePaint = "paint";
    private const string StagePaintExclusive = "paintExclusive";
    private const string StageSubmit = "submit";
    private const string StageReadback = "readback";
    private const string StageCopyMap = "copyMap";

    private static readonly string[] StageColumns =
    {
        StageInterval, StageCompose, StageUi, StageBackdrop, StageBlur, StageComposeWindow,
        StagePresentWindow, StageEmulatedFace, StagePaint, StagePaintExclusive,
        StageSubmit, StageReadback, StageCopyMap,
    };

    private static readonly object RegistryGate = new();
    private static readonly Dictionary<string, WindowAccount> Accounts = new(StringComparer.Ordinal);

    /// <summary>记一次「实际上屏」并结算与上一次上屏的间隔（T_interval，高精度时基）。</summary>
    /// <param name="windowId">窗口标识（唯一归属键）。</param>
    public static void RecordDelivered(string windowId)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;

        // TickCount64 粒度约 15.6 ms，量 60 Hz 帧间隔会量化成 1~2 档；改用 Stopwatch 时基。
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (account.Gate)
        {
            if (account.LastDeliveredTick != 0 && now >= account.LastDeliveredTick)
            {
                var microseconds = (now - account.LastDeliveredTick) * 1_000_000d
                                   / System.Diagnostics.Stopwatch.Frequency;
                account.Ledger.RecordStage(StageInterval, microseconds / 1000d);
            }

            account.LastDeliveredTick = now;
            account.DeliveredCount++;
        }
    }

    /// <summary>记一次 Compose 墙钟（T_compose）与本次分配的字节数。</summary>
    public static void RecordCompose(string windowId, double wallMs, long allocBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StageCompose, wallMs);
            account.ComposeCount++;
            account.AllocBytes += Math.Max(0, allocBytes);
        }
    }

    /// <summary>记一次 UI 线程交付/上屏耗时（T_ui）。</summary>
    public static void RecordUi(string windowId, double ms)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate) account.Ledger.RecordStage(StageUi, ms);
    }

    /// <summary>A：记一次背板驱动（总耗时、拷贝/分配字节）。</summary>
    public static void RecordBackdrop(string windowId, double totalMs, long copyBytes, long allocBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StageBackdrop, totalMs);
            account.CopyBytesBackdrop += Math.Max(0, copyBytes);
            account.AllocBytes += Math.Max(0, allocBytes);
        }
    }

    /// <summary>
    /// B：记一次模糊。窗口标识可为 null（旧 <see cref="SurfacePaintEngine"/> 路径不带窗口身份）——
    /// null 时只丢弃样本，不把无窗口样本混进任何窗口的分位。
    /// </summary>
    public static void RecordBlur(string? windowId, double ms, int pixels)
    {
        if (!Enabled || string.IsNullOrEmpty(windowId)) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StageBlur, ms);
            account.BlurCalls++;
            account.BlurPixels += Math.Max(0, pixels);
        }
    }

    /// <summary>C：记一次整窗像素合成阶段（页底 + 页场 + 逐卡落笔）。</summary>
    public static void RecordComposeWindow(string windowId, double ms, long copyBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StageComposeWindow, ms);
            account.CopyBytesCompose += Math.Max(0, copyBytes);
        }
    }

    /// <summary>D：记一次控件绘制总耗时（含快照贴图与模拟面回退）。</summary>
    public static void RecordPaintControl(string windowId, double ms)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StagePaint, ms);
            account.PaintControls++;
        }
    }

    /// <summary>D：记一次控件绘制中「不含模拟面」的独占耗时（可加集合用；paint = paintExclusive + emulatedFace）。</summary>
    public static void RecordPaintExclusive(string windowId, double ms)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate) account.Ledger.RecordStage(StagePaintExclusive, ms);
    }

    /// <summary>D/F：记一次模拟面回退（耗时、分配/拷贝字节）。</summary>
    public static void RecordEmulatedFace(string windowId, double ms, long allocBytes, long copyBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StageEmulatedFace, ms);
            account.EmulatedFaceCount++;
            account.AllocBytes += Math.Max(0, allocBytes);
            account.CopyBytesEmulated += Math.Max(0, copyBytes);
        }
    }

    /// <summary>E：记一次整窗上屏（blit 耗时与字节）。</summary>
    public static void RecordPresentWindow(string windowId, double ms, long copyBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StagePresentWindow, ms);
            account.PresentWindows++;
            account.CopyBytesPresent += Math.Max(0, copyBytes);
        }
    }

    /// <summary>E：记一次逐控件区域上屏（blit 耗时与字节）。</summary>
    public static void RecordPresentRegion(string windowId, double ms, long copyBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.PresentRegions++;
            account.CopyBytesPresent += Math.Max(0, copyBytes);
        }
    }

    /// <summary>F：记一条降级原因（按原因计数，窗口结束后清零）。</summary>
    public static void RecordDegradation(string windowId, string? reason, int count = 1)
    {
        if (!Enabled || string.IsNullOrEmpty(reason) || count <= 0) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.DegradeReasons[reason] =
                (account.DegradeReasons.TryGetValue(reason, out var current) ? current : 0) + count;
        }
    }

    /// <summary>G：记一次跨边界提交（引擎端口调用墙钟）。</summary>
    public static void RecordSubmit(string windowId, double ms)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate) account.Ledger.RecordStage(StageSubmit, ms);
    }

    /// <summary>G：记一次回读（响应解析 + 像素可见性判定）。</summary>
    public static void RecordReadback(string windowId, double ms)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate) account.Ledger.RecordStage(StageReadback, ms);
    }

    /// <summary>G：记一次像素拷贝/映射。</summary>
    public static void RecordCopyMap(string windowId, double ms, long copyBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate)
        {
            account.Ledger.RecordStage(StageCopyMap, ms);
            account.CopyBytesReadback += Math.Max(0, copyBytes);
        }
    }

    /// <summary>G/E：只累计回读像素字节（批量路径逐卡拷贝不产生独立可配对的耗时样本）。</summary>
    public static void RecordCopyBytes(string windowId, long copyBytes)
    {
        if (!Enabled) return;
        var account = GetOrCreate(windowId);
        if (account is null) return;
        lock (account.Gate) account.CopyBytesReadback += Math.Max(0, copyBytes);
    }

    /// <summary>
    /// 取出该窗口当前的聚合结果并清零窗口（阶段样本 + 计数）；无账或无样本时各分位为 null。
    /// <para>不重置「上一次上屏时刻」：跨窗口边界的首个间隔仍需与上一窗口末次上屏对齐。</para>
    /// </summary>
    public static SurfaceFrameStageSnapshot Drain(string windowId)
    {
        var account = Get(windowId);
        if (account is null) return SurfaceFrameStageSnapshot.Empty;

        lock (account.Gate)
        {
            var snapshot = BuildSnapshot(account);
            Reset(account);
            return snapshot;
        }
    }

    /// <summary>
    /// 只读采样（**主动采样的唯一入口**）：取当前聚合结果但不重置账本。
    /// <para>与 <see cref="Drain"/> 的差异只在「是否清零」；周期打印禁令后，健康快照按需采样必须幂等，
    /// 否则两个消费者（健康面/脚本）会读到不同的值。</para>
    /// </summary>
    public static SurfaceFrameStageSnapshot Peek(string windowId)
    {
        var account = Get(windowId);
        if (account is null) return SurfaceFrameStageSnapshot.Empty;
        lock (account.Gate) return BuildSnapshot(account);
    }

    private static SurfaceFrameStageSnapshot BuildSnapshot(WindowAccount account)
    {
        return new SurfaceFrameStageSnapshot
        {
            P50IntervalMs = P50(account, StageInterval),
            P95IntervalMs = P95(account, StageInterval),
            P50ComposeMs = P50(account, StageCompose),
            P95ComposeMs = P95(account, StageCompose),
            P50UiMs = P50(account, StageUi),
            P95UiMs = P95(account, StageUi),
            P50BackdropMs = P50(account, StageBackdrop),
            P95BackdropMs = P95(account, StageBackdrop),
            P50BlurMs = P50(account, StageBlur),
            P95BlurMs = P95(account, StageBlur),
            P50ComposeWindowMs = P50(account, StageComposeWindow),
            P95ComposeWindowMs = P95(account, StageComposeWindow),
            P50PresentWindowMs = P50(account, StagePresentWindow),
            P95PresentWindowMs = P95(account, StagePresentWindow),
            P50EmulatedFaceMs = P50(account, StageEmulatedFace),
            P95EmulatedFaceMs = P95(account, StageEmulatedFace),
            P50PaintMs = P50(account, StagePaint),
            P95PaintMs = P95(account, StagePaint),
            P50PaintExclusiveMs = P50(account, StagePaintExclusive),
            P95PaintExclusiveMs = P95(account, StagePaintExclusive),
            P50SubmitMs = P50(account, StageSubmit),
            P95SubmitMs = P95(account, StageSubmit),
            P50ReadbackMs = P50(account, StageReadback),
            P95ReadbackMs = P95(account, StageReadback),
            P50CopyMapMs = P50(account, StageCopyMap),
            P95CopyMapMs = P95(account, StageCopyMap),
            CopyBytesBackdrop = account.CopyBytesBackdrop,
            CopyBytesCompose = account.CopyBytesCompose,
            CopyBytesPresent = account.CopyBytesPresent,
            CopyBytesEmulated = account.CopyBytesEmulated,
            CopyBytesReadback = account.CopyBytesReadback,
            AllocBytes = account.AllocBytes,
            ComposeCount = account.ComposeCount,
            DeliveredCount = account.DeliveredCount,
            WindowComposeGap = account.ComposeCount - account.DeliveredCount,
            EmulatedFaceCount = account.EmulatedFaceCount,
            BlurCalls = account.BlurCalls,
            BlurPixels = account.BlurPixels,
            PaintControls = account.PaintControls,
            PresentWindows = account.PresentWindows,
            PresentRegions = account.PresentRegions,
            DroppedSamples = account.DroppedSamples,
            DegradeReasons = RenderDegradeReasons(account.DegradeReasons),
        };
    }

    /// <summary>窗口销毁：丢弃该窗口的账（生命周期 = 窗口生命周期，不留跨窗残留）。</summary>
    public static void Forget(string windowId)
    {
        if (string.IsNullOrEmpty(windowId)) return;
        lock (RegistryGate) Accounts.Remove(windowId);
    }

    private static WindowAccount? Get(string windowId)
    {
        if (string.IsNullOrEmpty(windowId)) return null;
        lock (RegistryGate) return Accounts.TryGetValue(windowId, out var account) ? account : null;
    }

    private static WindowAccount? GetOrCreate(string windowId)
    {
        if (string.IsNullOrEmpty(windowId)) return null;
        lock (RegistryGate)
        {
            if (Accounts.TryGetValue(windowId, out var account)) return account;
            account = new WindowAccount();
            Accounts[windowId] = account;
            return account;
        }
    }

    private static void Reset(WindowAccount account)
    {
        account.Ledger.ResetStages();
        account.DegradeReasons.Clear();
        account.ComposeCount = 0;
        account.DeliveredCount = 0;
        account.EmulatedFaceCount = 0;
        account.BlurCalls = 0;
        account.BlurPixels = 0;
        account.PaintControls = 0;
        account.PresentWindows = 0;
        account.PresentRegions = 0;
        account.CopyBytesBackdrop = 0;
        account.CopyBytesCompose = 0;
        account.CopyBytesPresent = 0;
        account.CopyBytesEmulated = 0;
        account.CopyBytesReadback = 0;
        account.AllocBytes = 0;
    }

    private static double? P50(WindowAccount account, string column) => Percentile(account, column, 0.50);

    private static double? P95(WindowAccount account, string column) => Percentile(account, column, 0.95);

    private static double? Percentile(WindowAccount account, string column, double percentile)
    {
        if (!account.Ledger.TryReadStage(column, out var sample)) return null;
        var value = percentile <= 0.50 ? sample.P50Ms : sample.P95Ms;
        return Math.Round(value, 2);
    }

    private static string RenderDegradeReasons(Dictionary<string, int> reasons)
    {
        if (reasons.Count == 0) return "-";
        var builder = new StringBuilder();
        foreach (var pair in reasons)
        {
            if (builder.Length > 0) builder.Append(';');
            builder.Append(pair.Key).Append(':').Append(pair.Value.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static bool ReadSwitch(string name, bool defaultValue)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (raw is null) return defaultValue;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>单个窗口的阶段账（锁 + 样本 + 计数）；生命周期 = 窗口生命周期。</summary>
    private sealed class WindowAccount
    {
        internal readonly object Gate = new();
        internal readonly StageTimingLedger Ledger = CreateLedger();
        internal readonly Dictionary<string, int> DegradeReasons = new(StringComparer.Ordinal);

        internal long LastDeliveredTick;
        internal long ComposeCount;
        internal long DeliveredCount;
        internal long EmulatedFaceCount;
        internal long BlurCalls;
        internal long BlurPixels;
        internal long PaintControls;
        internal long PresentWindows;
        internal long PresentRegions;
        internal long CopyBytesBackdrop;
        internal long CopyBytesCompose;
        internal long CopyBytesPresent;
        internal long CopyBytesEmulated;
        internal long CopyBytesReadback;
        internal long AllocBytes;

        internal long DroppedSamples
        {
            get
            {
                long sum = 0;
                foreach (var column in StageColumns)
                {
                    if (Ledger.TryReadStage(column, out var sample)) sum += sample.Dropped;
                }

                return sum;
            }
        }

        private static StageTimingLedger CreateLedger()
        {
            var ledger = new StageTimingLedger(Capacity);
            ledger.RegisterStageColumns(StageColumns);
            return ledger;
        }
    }
}

/// <summary>一次窗口聚合的帧阶段读数（日志载荷唯一形态；null = 本窗口无该阶段样本）。</summary>
public sealed class SurfaceFrameStageSnapshot
{
    /// <summary>空快照（无账窗口）。</summary>
    public static readonly SurfaceFrameStageSnapshot Empty = new() { DegradeReasons = "-" };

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
    public double? P50PaintExclusiveMs { get; init; }
    public double? P95PaintExclusiveMs { get; init; }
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

    /// <summary>本窗口合成次数 − 本窗口实际新上屏次数（窗口口径；与进程口径的 <c>processComposeGap</c> 不同名）。</summary>
    public long WindowComposeGap { get; init; }

    public long EmulatedFaceCount { get; init; }
    public long BlurCalls { get; init; }
    public long BlurPixels { get; init; }
    public long PaintControls { get; init; }
    public long PresentWindows { get; init; }
    public long PresentRegions { get; init; }

    /// <summary>本窗口因容量满被丢弃的样本总数（0 = 分位覆盖了全部样本）。</summary>
    public long DroppedSamples { get; init; }

    public string DegradeReasons { get; init; } = "-";
}
