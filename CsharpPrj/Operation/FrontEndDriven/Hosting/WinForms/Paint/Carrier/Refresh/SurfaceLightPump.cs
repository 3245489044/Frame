#nullable enable

using System;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Ports;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 光场通道泵（**进程内唯一生产者**）：低频经引擎表面端口采样光场，
/// 解析后整帧发布到 <see cref="SurfaceLightRegistry"/>；两个载体只读同一份结果。
/// <para>没有引擎端口（宿主未加载引擎）⇒ 发布 null，载体保持声明值；不伪造动态光。</para>
/// <para>锚点生命周期：泵是进程级单例，锚点只提供 DPI 与「UI 是否还活着」两个事实。
/// 因此锚点窗口销毁后 <see cref="EnsureStarted"/> 允许换锚（重绑），且换锚**不重启**节拍；
/// 锚点缺失期间只记原因、保留上一帧，绝不向全进程发布 null——那是把一个窗口的死亡放大成所有窗口的光场故障。</para>
/// </summary>
internal static class SurfaceLightPump
{
    private const int IntervalMs = 1000;
    // E8：发布 null 的时机必须与读者判 stale 的窗口同源（单一常量），否则 3–5s 会出现「载体已无光、泵仍认为有光」。
    private const int RetryTicks = SurfaceLightRegistry.StaleTtlMs / IntervalMs;

    private static readonly object Gate = new();
    private static System.Windows.Forms.Timer? _timer;
    private static int _idleTicks;
    private static bool _pullInProgress;
    private static int _pixelScaleDpi = 96;
    private static Control? _anchor;
    private static volatile SurfaceLightLook _look = SurfaceLightLook.Empty;
    private static long _ticks;
    private static long _published;
    private static long _lastPublishTick;
    private static string _lastReason = "not-started";
    private static int _uiThreadId;

    /// <summary>光泵可判定状态：是否起表、在哪个线程起表、tick/发布计数与最近判定原因。</summary>
    internal readonly record struct SurfaceLightPumpStatus(
        bool Started,
        int UiThreadId,
        long Ticks,
        long Published,
        string LastReason,
        long LastPublishTick);

    /// <summary>光泵状态快照（诊断/测试；无帧时用 <see cref="SurfaceLightPumpStatus.LastReason"/> 判定原因）。</summary>
    internal static SurfaceLightPumpStatus Status
    {
        get
        {
            lock (Gate)
            {
                return new SurfaceLightPumpStatus(
                    _timer is not null,
                    _uiThreadId,
                    System.Threading.Interlocked.Read(ref _ticks),
                    System.Threading.Interlocked.Read(ref _published),
                    _lastReason,
                    System.Threading.Interlocked.Read(ref _lastPublishTick));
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
    /// 首次需要光时惰性启动；锚点窗口销毁后再调用即**换锚**（必须在含消息循环的 UI 线程调用）。
    /// <para>调用点每帧 <c>Resolve</c> 都会进来：锚点仍有效 ⇒ 直接返回，不产生任何状态写入
    /// （单窗体正常场景与修前逐位一致）；锚点已销毁 ⇒ 换到新窗口并复位退化计数。</para>
    /// </summary>
    public static void EnsureStarted(Control anchor)
    {
        // 死锚点不接受：否则「启动」等于把一个必然 anchor-missing 的泵固定下来。
        if (anchor.IsDisposed) return;

        var started = false;
        var reanchored = false;
        lock (Gate)
        {
            if (_timer is null)
            {
                _pixelScaleDpi = DpiOf(anchor);
                _anchor = anchor;
                _uiThreadId = Environment.CurrentManagedThreadId;
                _lastReason = "started";

                _timer = new System.Windows.Forms.Timer { Interval = IntervalMs };
                _timer.Tick += (_, _) => Pull();
                _timer.Start();
                started = true;
            }
            else if (!IsAnchorAlive(_anchor))
            {
                // 换锚：泵与节拍沿用，只把「DPI 来源 / 存活探针」指向新窗口。
                // 这是锚点唯一可重建的路径——修前这里被「已起表就早退」堵死，重绑结构性不可达。
                _anchor = anchor;
                _pixelScaleDpi = DpiOf(anchor);
                _idleTicks = 0;
                reanchored = true;
            }
        }

        if (started)
        {
            // uiThread/messageLoop 属进程级事实，唯一播报点是 surface.frame.host_ready；这里只报本泵的启动状态与节拍，
            // 同一事实不读两处（两处各读一份会漂移，读者无法判断哪份是当前结论）。
            FrontEndDrivenLog.Log("surface.light.pump_started", new
            {
                started = true,
                intervalMs = IntervalMs,
            });
        }
        else if (reanchored)
        {
            // 复用已登记的原因键（不新增日志登记）：换锚是状态变化，不是新的日志事实类型。
            SetReason("reanchored", "anchor-window-replaced");
        }
    }

    /// <summary>锚点是否仍可用作 DPI 来源与存活探针（释放即失效；句柄重建不改变有效性）。</summary>
    private static bool IsAnchorAlive(Control? anchor) => anchor is not null && !anchor.IsDisposed;

    private static int DpiOf(Control anchor) => anchor.DeviceDpi > 0 ? anchor.DeviceDpi : 96;

    /// <summary>
    /// 测试隔离用：放弃当前表并清空锚点/计数（生产路径不调用——生产以换锚代替重启）。
    /// <para>没有它，进程级泵的锚点会跨用例泄漏，重锚判据只能靠执行顺序碰运气。</para>
    /// <para>不在此处 <c>Dispose</c> 旧表：它可能属于已经结束的测试线程，跨线程释放会抛/挂；
    /// 弃引用即失联（弃表后的 Tick 因锚点为 null 只记 <c>anchor-missing</c>，不再发布 null）。</para>
    /// </summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _timer = null;
            _anchor = null;
            _pixelScaleDpi = 96;
            _uiThreadId = 0;
            _idleTicks = 0;
            _pullInProgress = false;
            System.Threading.Interlocked.Exchange(ref _ticks, 0);
            System.Threading.Interlocked.Exchange(ref _published, 0);
            System.Threading.Interlocked.Exchange(ref _lastPublishTick, 0);
            _lastReason = "not-started";
        }
    }

    /// <summary>屏幕覆盖区（屏幕 DIP）；与 <See cref="Pull"/> 的换算同一口径，供无帧回落帧使用。</summary>
    internal static SurfaceLightCoverage ScreenCoverage(Control anchor)
    {
        var screen = SystemInformation.VirtualScreen;
        var dpi = BorderUnits.NormalizeDpi(anchor.DeviceDpi > 0
            ? anchor.DeviceDpi
            : (_pixelScaleDpi > 0 ? _pixelScaleDpi : 96));
        var loc = SurfaceLocMath.ScreenCoverageOf(
            screen.X, screen.Y, screen.Width, screen.Height, BorderUnits.BaseDpi / dpi);
        return new SurfaceLightCoverage(loc.X, loc.Y, loc.Width, loc.Height);
    }

    private static void Pull()
    {
        System.Threading.Interlocked.Increment(ref _ticks);
        if (_pullInProgress) return;
        _pullInProgress = true;
        try
        {
            // 锚点是取样的前置条件（覆盖率按它的 DPI 换算）：先判它，原因码才指向根因，
            // 也不会让「引擎端口缺失」掩盖「锚点已销毁」这个单窗口事实。
            var anchor = _anchor;
            if (!IsAnchorAlive(anchor))
            {
                // 锚点消失只影响「本拍取不到新帧」，不是全进程光场失效：
                // 这里**不得**进 DegradeIfIdle（它会发布 null 把所有窗口的环境光/指针光一起熄灭）。
                // 保留上一帧 + 记录降级证据，等下一个活窗口经 EnsureStarted 换锚。
                SetReason("anchor-missing", "光泵锚点窗口已释放，等待换锚");
                SkinDiagnostics.RecordLightDegraded(
                    SkinDiagnostics.LightDegradedStages.Pump, "anchor-missing", "anchor-window-disposed");
                return;
            }

            if (WinFormsSurfacePorts.Engine is not { } port)
            {
                // 原因码 port-missing：引擎表面端口未装配（宿主未加载引擎）⇒ 明确判定，而不是静默 null。
                SetReason("port-missing", "引擎表面端口未装配");
                DegradeIfIdle();
                return;
            }

            _idleTicks = 0;
            // 覆盖区唯一换算入口（ScreenCoverage）；像素矩形由同一 DIP 结果取整，避免两套 DPI/scale 计算漂移。
            var coverage = ScreenCoverage(anchor!);
            var rect = new SurfaceScreenRectLoc(
                (int)Math.Round(coverage.X), (int)Math.Round(coverage.Y),
                Math.Max(1, (int)Math.Round(coverage.Width)), Math.Max(1, (int)Math.Round(coverage.Height)));

            var request = new SurfaceLightSampleRequest(
                rect.X, rect.Y, rect.Width, rect.Height, _look);
            if (!port.TrySampleLight(in request, out var frame, out var sampleReason) || frame is null)
            {
                // 光场与像素走同一引擎端口：失败码前缀由端口给出（port-missing / port-parse-null /
                // port-exception / light-coverage-invalid），本泵只做降级节奏与可见化。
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

            SurfaceLightRegistry.Publish(frame);
            var published = System.Threading.Interlocked.Increment(ref _published);
            System.Threading.Interlocked.Exchange(ref _lastPublishTick, Environment.TickCount64);
            SetReason("publishing", "frame");
            if (published == 1)
            {
                FrontEndDrivenLog.Log("surface.light.pump_published", new
                {
                    coverage = new { rect.X, rect.Y, rect.Width, rect.Height },
                    cells = frame.Cells.Length,
                    uiThread = _uiThreadId,
                });
            }
        }
        catch (Exception ex)
        {
            // 原因码 port-exception：端口调用本身抛出（跨 ALC 类型/序列化等）。
            SetReason("port-exception", ex.GetType().Name + ":" + ex.Message);
            SkinDiagnostics.RecordLightDegraded(
                SkinDiagnostics.LightDegradedStages.Pump, "port-exception", ex.GetType().Name + ":" + ex.Message);
            // 通道异常只能降级为「无帧」，不得让绘制线程承担光计算。
            DegradeIfIdle();
        }
        finally
        {
            _pullInProgress = false;
        }
    }

    /// <summary>测试/诊断用：手工推进一拍（与 Timer.Tick 同一路径）。</summary>
    internal static void PullOnce() => Pull();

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
        if (changed)
        {
            // publishing = 成功发布新帧，不是失败：旧实现复用「取帧失败」模板，
            // 于是每次正常发布都留一条 WARNING「取帧失败」（2026-11-12 日志 L149 实证）。
            // 成功与失败必须分属两个 msgId，级别才与行为一致。
            if (string.Equals(reason, "publishing", StringComparison.Ordinal))
                FrontEndDrivenLog.Log("surface.light.pump_reason_ok", new { reason, detail });
            else
                FrontEndDrivenLog.Log("surface.light.pump_reason", new { reason, detail });
        }
    }

    /// <summary>
    /// 无帧（端口缺失/调用抛错/快照解析失败）退化：连续 <see cref="RetryTicks"/> 次后发布 null（载体保持声明值）。
    /// <para>入口只有「全进程都没有可用光场」这一类事实；锚点消失属单窗口事实，**不**走这里（见 <see cref="Pull"/>）。</para>
    /// </summary>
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
