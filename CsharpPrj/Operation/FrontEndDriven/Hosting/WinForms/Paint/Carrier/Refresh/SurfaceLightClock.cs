#nullable enable

using System;
using System.Threading;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Ports;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 光场单钟（**进程内唯一光采样节拍**）：后台线程按固定周期采样引擎光场，解析后把
/// **不可变**帧发布到 <see cref="SurfaceLightRegistry"/>；载体只读快照。
/// <para>为什么必须离开 UI 线程：旧实现在 <c>System.Windows.Forms.Timer.Tick</c> 里同步
/// <c>port.TrySampleLight</c>（整屏覆盖区采样），一次采样就把消息循环按住几十毫秒，
/// 拖拽/飞行期与 1Hz 节拍叠加成可感知停顿（E-05）。</para>
/// <para>为什么零 UI 类型：钟只在 UI 线程读一次锚点事实（DPI + 虚拟屏矩形），
/// 之后全部计算在后台；读控件属性会让采样线程与 UI 线程争用窗口消息。</para>
/// </summary>
internal static class SurfaceLightClock
{
    /// <summary>节拍周期（与读者判 stale 的窗口同源，见 <see cref="RetryTicks"/>）。</summary>
    internal const int IntervalMs = 1000;

    /// <summary>
    /// 采样线程选择开关（唯一回退口）：<c>false</c> ⇒ 不起表，改由调用方
    /// <see cref="PullOnce"/> 手工推进（诊断与旧路径复用同一采样体）。
    /// </summary>
    internal static bool UseBackgroundClock = true;

    // E8：发布 null 的时机必须与读者判 stale 的窗口同源（单一常量）。
    private const int RetryTicks = SurfaceLightRegistry.StaleTtlMs / IntervalMs;

    private static readonly object Gate = new();
    private static System.Threading.Timer? _timer;

    /// <summary>
    /// 锚点以不可变 record struct 的原子引用发布；后台采样只读取一次快照，
    /// 不与 UI 换锚共享可空字段的多次读取。
    /// </summary>
    private static SurfaceLightAnchorFacts? _anchor;
    private static int _uiThreadId;
    private static int _sampleThreadId;
    private static int _idleTicks;
    private static int _sampling;
    private static long _ticks;
    private static long _published;
    private static long _lastPublishTick;
    private static string _lastReason = "not-started";
    private static volatile SurfaceLightLook _look = SurfaceLightLook.Empty;

    /// <summary>锚点事实（UI 线程一次性读取；之后只被后台读）。</summary>
    /// <param name="PixelDpi">锚点窗口 DPI（0 ⇒ 按 96 兜底）。</param>
    /// <param name="ScreenX">虚拟屏左上 X（物理像素）。</param>
    /// <param name="ScreenY">虚拟屏左上 Y（物理像素）。</param>
    /// <param name="ScreenWidth">虚拟屏宽（物理像素）。</param>
    /// <param name="ScreenHeight">虚拟屏高（物理像素）。</param>
    internal readonly record struct SurfaceLightAnchorFacts(
        int PixelDpi, int ScreenX, int ScreenY, int ScreenWidth, int ScreenHeight);

    /// <summary>钟状态（诊断/验收唯一读取面：节拍数、发布数、采样线程与最近原因）。</summary>
    internal readonly record struct Status(
        bool Started,
        int UiThreadId,
        int SampleThreadId,
        long Ticks,
        long Published,
        string LastReason,
        long LastPublishTick)
    {
        /// <summary>采样线程是否已离开 UI 线程（E-05 的可判判据）。</summary>
        internal bool SamplingOffUiThread =>
            SampleThreadId != 0 && UiThreadId != 0 && SampleThreadId != UiThreadId;
    }

    /// <summary>当前状态快照。</summary>
    internal static Status Snapshot
    {
        get
        {
            lock (Gate)
            {
                return new Status(
                    _timer is not null || (!UseBackgroundClock && _anchor is not null),
                    _uiThreadId,
                    Volatile.Read(ref _sampleThreadId),
                    Interlocked.Read(ref _ticks),
                    Interlocked.Read(ref _published),
                    _lastReason,
                    Interlocked.Read(ref _lastPublishTick));
            }
        }
    }

    /// <summary>引擎光 look 子集（装配期由生效快照登记；空 ⇒ 引擎按覆盖区派生）。</summary>
    public static SurfaceLightLook Look
    {
        get => _look;
        set => _look = value ?? SurfaceLightLook.Empty;
    }

    /// <summary>
    /// 登记/更换锚点事实（必须在含消息循环的 UI 线程调用）。
    /// <para>节拍只起一次：换锚只换事实，不重启表（重启会引入一拍真空）。</para>
    /// </summary>
    /// <param name="facts">锚点事实（由调用方在 UI 线程读取）。</param>
    internal static void EnsureStarted(in SurfaceLightAnchorFacts facts)
    {
        var started = false;
        var reanchored = false;
        lock (Gate)
        {
            if (_anchor is null)
            {
                _anchor = facts;
                _uiThreadId = Environment.CurrentManagedThreadId;
                if (UseBackgroundClock)
                {
                    _timer = new System.Threading.Timer(static _ => Tick(), null, IntervalMs, IntervalMs);
                }

                _lastReason = "started";
                started = true;
            }
            else if (_anchor.Value != facts)
            {
                // 换锚：节拍沿用，只换 DPI/虚拟屏事实（已释放窗口不该继续决定覆盖率）。
                _anchor = facts;
                _idleTicks = 0;
                reanchored = true;
            }
        }

        if (started)
        {
            FrontEndDrivenLog.Log("surface.light.pump_started", new
            {
                started = true,
                intervalMs = IntervalMs,
                uiThread = _uiThreadId,
                background = UseBackgroundClock,
            });
        }
        else if (reanchored)
        {
            SetReason("reanchored", "anchor-facts-updated");
        }
    }

    /// <summary>屏幕覆盖区（屏幕 DIP）；与采样同一换算口径。</summary>
    /// <param name="pixelDpi">锚点 DPI（0 ⇒ 96）。</param>
    internal static SurfaceLightCoverage ScreenCoverage(int pixelDpi)
    {
        SurfaceLightAnchorFacts facts;
        lock (Gate) { facts = _anchor ?? default; }
        return ScreenCoverageOf(pixelDpi > 0 ? new SurfaceLightAnchorFacts(
            pixelDpi, facts.ScreenX, facts.ScreenY, facts.ScreenWidth, facts.ScreenHeight) : facts);
    }

    /// <summary>测试/诊断/回退：手工推进一拍（走与后台钟**完全相同**的采样体）。</summary>
    internal static void PullOnce() => Tick();

    /// <summary>测试隔离：弃表并清空锚点与计数（生产路径不调用）。</summary>
    internal static void ResetForTests()
    {
        System.Threading.Timer? timer;
        lock (Gate)
        {
            timer = _timer;
            _timer = null;
            _anchor = null;
            _uiThreadId = 0;
            _idleTicks = 0;
            Interlocked.Exchange(ref _sampling, 0);
            Interlocked.Exchange(ref _sampleThreadId, 0);
            Interlocked.Exchange(ref _ticks, 0);
            Interlocked.Exchange(ref _published, 0);
            Interlocked.Exchange(ref _lastPublishTick, 0);
            _lastReason = "not-started";
        }

        // 必须 Dispose 旧 Timer：只清字段会让回调继续存活并访问已重置状态。
        timer?.Dispose();
    }

    private static void Tick()
    {
        Interlocked.Increment(ref _ticks);
        // 单飞：上一拍未结束 ⇒ 本拍跳过（不排队、不并发采样同一覆盖区）。
        if (Interlocked.Exchange(ref _sampling, 1) == 1) return;
        try
        {
            Sample();
        }
        finally
        {
            Volatile.Write(ref _sampling, 0);
        }
    }

    private static void Sample()
    {
        // 采样线程事实：诊断与门禁判据（进程级不变量：采样不得在 UI 线程上跑）。
        Interlocked.Exchange(ref _sampleThreadId, Environment.CurrentManagedThreadId);
        try
        {
            // 一次读取不可变快照；采样与 coverage 使用同一代锚点，避免中途换锚产生混合坐标。
            SurfaceLightAnchorFacts? facts;
            lock (Gate) { facts = _anchor; }
            if (facts is not { } anchor)
            {
                // 锚点缺失只记原因、保留上一帧：不把「没有窗口」放大成全进程光场故障。
                SetReason("anchor-missing", "光时钟无锚点事实，等待换锚");
                SkinDiagnostics.RecordLightDegraded(
                    SkinDiagnostics.LightDegradedStages.Pump, "anchor-missing", "anchor-facts-missing");
                return;
            }

            if (WinFormsSurfacePorts.Engine is not { } port)
            {
                SetReason("port-missing", "引擎表面端口未装配");
                DegradeIfIdle();
                return;
            }

            _idleTicks = 0;
            var coverage = ScreenCoverageOf(anchor);
            var rect = new SurfaceScreenRectLoc(
                (int)Math.Round(coverage.X), (int)Math.Round(coverage.Y),
                Math.Max(1, (int)Math.Round(coverage.Width)), Math.Max(1, (int)Math.Round(coverage.Height)));

            var request = new SurfaceLightSampleRequest(rect.X, rect.Y, rect.Width, rect.Height, _look);
            if (!port.TrySampleLight(in request, out var frame, out var sampleReason) || frame is null)
            {
                var (code, detail) = ClassifySampleFailure(sampleReason);
                SetReason(code, detail);
                if (!string.Equals(code, "port-missing", StringComparison.Ordinal))
                {
                    SkinDiagnostics.RecordLightDegraded(
                        SkinDiagnostics.LightDegradedStages.Pump, code, Clip(detail, 160));
                }

                DegradeIfIdle();
                return;
            }

            // 唯一发布点：帧是不可变快照（发布后不再被本类修改）。
            SurfaceLightRegistry.Publish(frame);
            var published = Interlocked.Increment(ref _published);
            Interlocked.Exchange(ref _lastPublishTick, Environment.TickCount64);
            SetReason("publishing", "frame");
            if (published == 1)
            {
                FrontEndDrivenLog.Log("surface.light.pump_published", new
                {
                    coverage = new { rect.X, rect.Y, rect.Width, rect.Height },
                    cells = frame.Cells.Length,
                    sampleThread = Volatile.Read(ref _sampleThreadId),
                    uiThread = _uiThreadId,
                });
            }
        }
        catch (Exception ex)
        {
            SetReason("port-exception", ex.GetType().Name + ":" + ex.Message);
            SkinDiagnostics.RecordLightDegraded(
                SkinDiagnostics.LightDegradedStages.Pump, "port-exception", ex.GetType().Name + ":" + ex.Message);
            DegradeIfIdle();
        }
    }

    private static SurfaceLightCoverage ScreenCoverageOf(in SurfaceLightAnchorFacts facts)
    {
        var dpi = BorderUnits.NormalizeDpi(facts.PixelDpi > 0 ? facts.PixelDpi : 96);
        var loc = SurfaceLocMath.ScreenCoverageOf(
            facts.ScreenX, facts.ScreenY, facts.ScreenWidth, facts.ScreenHeight, BorderUnits.BaseDpi / dpi);
        return new SurfaceLightCoverage(loc.X, loc.Y, loc.Width, loc.Height);
    }

    /// <summary>端口失败码 → (原因码, 明细)：前缀即原因码，其余为可定位明细。</summary>
    private static (string Code, string Detail) ClassifySampleFailure(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return ("port-parse-null", reason ?? string.Empty);
        var separator = reason.IndexOf(':');
        if (separator <= 0) return (reason, reason);
        return (reason.Substring(0, separator), reason.Substring(separator + 1));
    }

    /// <summary>记录最近判定原因；仅原因变化时写一条日志，避免 1s 节拍刷屏。</summary>
    private static void SetReason(string reason, string detail)
    {
        var changed = false;
        lock (Gate)
        {
            if (!string.Equals(_lastReason, reason, StringComparison.Ordinal))
            {
                _lastReason = reason;
                changed = true;
            }
        }

        if (!changed) return;
        // publishing = 成功发布新帧，不是失败：成功与失败必须分属两个 msgId。
        if (string.Equals(reason, "publishing", StringComparison.Ordinal))
            FrontEndDrivenLog.Log("surface.light.pump_reason_ok", new { reason, detail });
        else
            FrontEndDrivenLog.Log("surface.light.pump_reason", new { reason, detail });
    }

    /// <summary>连续取不到帧 ⇒ 发布 null（载体保持声明值）；锚点缺失不走这里。</summary>
    private static void DegradeIfIdle()
    {
        _idleTicks++;
        if (_idleTicks < RetryTicks) return;
        _idleTicks = 0;
        SurfaceLightRegistry.Publish(null);
        var reason = _lastReason;
        FrontEndDrivenLog.Log("surface.light.pump_null", new { reason, ticks = RetryTicks });
    }

    /// <summary>诊断用：截断引擎快照，避免一次性日志被整帧 cells 撑爆。</summary>
    private static string Clip(string? value, int limit)
    {
        if (value is null) return "<null>";
        return value.Length <= limit ? value : value.Substring(0, limit) + "...";
    }
}
