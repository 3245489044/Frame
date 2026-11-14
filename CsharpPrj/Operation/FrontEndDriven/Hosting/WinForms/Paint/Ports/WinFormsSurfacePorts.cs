#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.Registry;
using Share.SurfacePaint.Engine;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using TConfig;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Ports;

/// <summary>WinForms 端口宿主（装配期设置一次；框架侧经端口读取）。</summary>
internal static class WinFormsSurfacePorts
{
    /// <summary>引擎帧端口（未装配 ⇒ 引擎帧路径关闭）。</summary>
    internal static ISurfaceEnginePort? Engine { get; set; }

    /// <summary>事件日志端口（默认空实现）。</summary>
    internal static ISurfaceEventLog Log { get; set; } = NullSurfaceEventLog.Instance;

    /// <summary>装配期唯一接线点（幂等）：引擎/日志端口 + 兼容层日志与字体缺省。</summary>
    internal static void Configure()
    {
        Engine = WinFormsSurfaceEnginePort.Instance;
        Log = WinFormsSurfaceLog.Instance;
        Share.SurfacePaint.Ambient.SurfaceAmbientLog.Log = Log;
        // 兼容层（Share.SurfacePaint.Compat）日志/字体缺省的唯一注入点：
        // 使下沉后的 SkinDiagnostics / SurfaceFontResolver 不反向依赖 FrontEndDriven。
        Share.SurfacePaint.Compat.SurfaceCompatLog.Sink = FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log;
        Share.SurfacePaint.Compat.SurfaceFontDefaults.FallbackFamily = FrontEndDrivenConstants.DefaultFontFamily;
    }

    static WinFormsSurfacePorts() => Configure();
}

/// <summary>
/// 引擎帧端口实现：把 <c>Engine_SurfaceFrame</c> 注册函数适配为 <see cref="ISurfaceEnginePort"/>。
/// <para>跨 ALC 类型/序列化异常收敛为 false + 原因（禁抛回绘制线程）。</para>
/// </summary>
internal sealed class WinFormsSurfaceEnginePort : ISurfaceEnginePort
{
    /// <summary>单例（注册表寻址无状态）。</summary>
    internal static readonly WinFormsSurfaceEnginePort Instance = new();

    /// <summary>就绪态复检窗口（毫秒）：注册表可能在装配后变化，但不得每帧寻址。</summary>
    private const int StatusRefreshMs = 5000;

    /// <summary>不可用闸门上限（毫秒）：超过就不再用「上次自报」挡住真实帧。</summary>
    private const int MaxGateMs = 60000;

    /// <summary>已注册未验证的原因码标签（Ready 但尚未取得引擎自报或真实帧成功）。</summary>
    internal const string UnverifiedReason = "engine-unverified";

    private static readonly object StatusGate = new();
    private static Func<string, string>? _port;
    private static Func<string, string>? _batchPort;

    /// <summary>最近一次引擎自报（引擎 <c>SurfaceRenderHealth</c> 的线格式投影，唯一可用性真源）。</summary>
    private static EngineSelfReport? _report;

    /// <summary>已验证可用：一次**真实帧**成功，或引擎自报 <c>usable=true</c>（探针通过不算）。</summary>
    private static bool _verified;

    /// <summary>真实帧调用闸门：在上次自报不可用/无自报后的重试时刻之前不再跨边界。</summary>
    private static long _gateUntilMs;

    /// <summary>无自报的失败（端口异常/空响应/解析失败）原因码。</summary>
    private static string _transportFault = string.Empty;

    private static long _checkedAt = long.MinValue / 2;

    /// <inheritdoc />
    public PortStatus Status
    {
        get
        {
            EnsureResolved();
            return BuildStatus(Environment.TickCount64);
        }
    }

    /// <summary>
    /// 三态判据：未注册 / 已注册未验证 / 已验证可用；不可用（引擎自报）另给
    /// <c>engine-&lt;state&gt;:&lt;kind&gt;@&lt;stage&gt;</c>，不再统一退化成一个 engine-error。
    /// <para>
    /// 「已注册未验证」只能是 <see cref="PortReadiness.Ready"/> 带未验证标签：验证本身必须来自一次真实帧，
    /// 若把它当 NotReady 拒调，就永远拿不到验证（与"探针绿但真实帧失败"是同一格陷阱的两面）。
    /// </para>
    /// </summary>
    private static PortStatus BuildStatus(long now)
    {
        if (_port is null)
        {
            return PortStatus.Missing(PortKind.Engine, SurfaceReasonCode.Of(SurfaceReason.PortMissing));
        }

        if (now < System.Threading.Volatile.Read(ref _gateUntilMs))
        {
            var blocked = _report is { Usable: false } observed ? observed.Code : _transportFault;
            if (!string.IsNullOrEmpty(blocked))
            {
                return PortStatus.NotReady(PortKind.Engine, blocked);
            }
        }

        return _verified
            ? PortStatus.Ready(PortKind.Engine)
            : new PortStatus(PortKind.Engine, PortReadiness.Ready, UnverifiedReason);
    }

    /// <summary>把一次真实帧的自报并入判据（框架不另计健康，只记最近自报与调用闸门）。</summary>
    private static void Observe(EngineSelfReport? report, bool succeeded, string reason)
    {
        lock (StatusGate)
        {
            var now = Environment.TickCount64;
            if (report is { } observed)
            {
                _report = observed;
                _transportFault = string.Empty;
                if (succeeded || observed.Usable)
                {
                    _verified = true;
                    System.Threading.Volatile.Write(ref _gateUntilMs, 0);
                    return;
                }

                _verified = false;
                // 退避由引擎自管：取它建议的 nextRetryMs，且不小于复检窗口，避免逐帧撞同一故障。
                var delay = Math.Clamp(Math.Max(observed.NextRetryMs, StatusRefreshMs), StatusRefreshMs, MaxGateMs);
                System.Threading.Volatile.Write(ref _gateUntilMs, now + delay);
                return;
            }

            if (succeeded)
            {
                _verified = true;
                return;
            }

            // 没拿到自报（端口异常/空响应/解析失败）：不冒充可用，按复检窗口闸门。
            _verified = false;
            _transportFault = string.IsNullOrEmpty(reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : reason;
            System.Threading.Volatile.Write(ref _gateUntilMs, now + StatusRefreshMs);
        }
    }

    /// <inheritdoc />
    public bool TryRender(EngineSurfaceRequest request, out EngineSurfaceFrame? frame, out string reason)
    {
        frame = null;
        var status = Status;
        if (!status.IsReady || _port is null)
        {
            reason = string.IsNullOrEmpty(status.Reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : status.Reason;
            return false;
        }

        try
        {
            frame = EngineSurfaceBridge.TryRender(_port, request, out reason, out var report, out var invoked);
            // 端口健康只由「真正发起的跨边界调用」驱动：本地校验失败（条目/体积超限）不得闸死整进程。
            if (invoked) Observe(report, frame is not null, reason);
            return frame is not null;
        }
        catch (OperationCanceledException)
        {
            // 取消是宿主意图，不是传输故障：原样上抛（帧泵按「未完成」记账，不触发闸门）。
            throw;
        }
        catch (Exception ex)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
            Observe(null, false, reason);
            return false;
        }
    }

    /// <summary>
    /// 批量渲染：优先走 <c>Engine_SurfaceFrameBatch</c>（一次调用多卡）；
    /// 批量函数未注册 ⇒ **自动回落**逐卡 <see cref="TryRender"/>（行为与批量路径未引入时一致）。
    /// </summary>
    public void TryRenderMany(
        System.Collections.Generic.IReadOnlyList<EngineSurfaceRequest> requests,
        EngineSurfaceFrame?[] frames, string[] reasons)
    {
        var status = Status;
        if (!status.IsReady || _port is null)
        {
            var missing = string.IsNullOrEmpty(status.Reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : status.Reason;
            for (var i = 0; i < requests.Count; i++) reasons[i] = missing;
            return;
        }

        if (_batchPort is not null)
        {
            try
            {
                var results = EngineSurfaceBridge.TryRenderMany(
                    _batchPort, requests, out var batchReasons, out var report, out var invoked);
                var anyFrame = false;
                var firstFailure = string.Empty;
                for (var i = 0; i < requests.Count; i++)
                {
                    frames[i] = results[i];
                    reasons[i] = batchReasons[i];
                    if (results[i] is not null) anyFrame = true;
                    else if (firstFailure.Length == 0) firstFailure = batchReasons[i];
                }

                if (invoked) Observe(report, anyFrame, firstFailure);
                return;
            }
            catch (OperationCanceledException)
            {
                // 取消不回落逐卡重试：整批保持「未完成」，由帧泵记账。
                throw;
            }
            catch (Exception ex)
            {
                // 批量通道异常不拖垮整帧：整批退回逐卡（逐卡再各自归因）。
                var reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
                Observe(null, false, reason);
                LogBatchFallback(reason);
                FallbackPerRequest(requests, frames, reasons, reason);
                return;
            }
        }

        LogBatchFallback("batch-port-missing");
        FallbackPerRequest(requests, frames, reasons, SurfaceReasonCode.Of(SurfaceReason.PortMissing));
    }

    /// <summary>
    /// 批量失败 ⇒ 逐卡回落（**唯一执行点**）：两段同构循环体合并，失败原因的回退值由调用点给出。
    /// <para>回退值只在逐卡自己也给不出原因时兜底。修前「批量端口缺失」分支直接把可能为空的
    /// <c>singleReason</c> 写进回执，于是「为什么没有帧」会退化成一个空串。</para>
    /// </summary>
    private void FallbackPerRequest(
        System.Collections.Generic.IReadOnlyList<EngineSurfaceRequest> requests,
        EngineSurfaceFrame?[] frames, string[] reasons, string fallbackReason)
    {
        for (var i = 0; i < requests.Count; i++)
        {
            if (TryRender(requests[i], out var frame, out var singleReason))
            {
                frames[i] = frame;
                reasons[i] = string.Empty;
            }
            else
            {
                frames[i] = null;
                reasons[i] = string.IsNullOrEmpty(singleReason) ? fallbackReason : singleReason;
            }
        }
    }

    /// <summary>批量通道不可用的低频可见化（窗口常量与执行体见 <see cref="Share.SurfacePaint.Compat.SurfaceLogEmission"/>）。</summary>
    private static void LogBatchFallback(string reason)
    {
        // 四步（判定 → 取折叠数 → 折叠行 → 主行）由声明层一次完成；调用点只给落盘方式。
        Share.SurfacePaint.Compat.SurfaceLogEmission.Emit(
            Share.SurfacePaint.Compat.SurfaceLogEmission.BatchFallbackKey,
            Share.SurfacePaint.Compat.SurfaceLogEmission.BatchFallbackMs,
            null,
            force: false,
            static (source, windowMs, suppressed) => Share.SurfacePaint.Compat.SurfaceCompatLog.Log(
                "surface.log.suppressed", new
                {
                    window = "global",
                    source,
                    windowMs,
                    suppressed,
                }),
            _ => Share.SurfacePaint.Compat.SurfaceCompatLog.Log("engine.batch.fallback", new { reason }));
    }

    /// <summary>解析端口一次（5s 复检）；缺失 ⇒ <see cref="PortReadiness.Missing"/>，不冒充可调用。</summary>
    private static void EnsureResolved()
    {
        var now = Environment.TickCount64;
        if (now - System.Threading.Volatile.Read(ref _checkedAt) < StatusRefreshMs) return;
        lock (StatusGate)
        {
            if (now - _checkedAt < StatusRefreshMs) return;
            var resolved = TryPort(out var port) ? port : null;
            if (!ReferenceEquals(resolved, _port))
            {
                // 端口换代（重新装配）：上一代的自报与验证不得继承，必须由新引擎的真实帧重新取得。
                _report = null;
                _verified = false;
                _transportFault = string.Empty;
                System.Threading.Volatile.Write(ref _gateUntilMs, 0);
            }

            _port = resolved;
            _batchPort = _port is null ? null : TryPortByKey("Engine_SurfaceFrameBatch");
            System.Threading.Volatile.Write(ref _checkedAt, now);
        }
    }

    /// <summary>引擎帧端口的具名入口（默认键）；解析本体只有 <see cref="TryPortByKey"/> 一处。</summary>
    private static bool TryPort(out Func<string, string>? port)
    {
        port = TryPortByKey("Engine_SurfaceFrame");
        return port is not null;
    }

    private static Func<string, string>? TryPortByKey(string key)
    {
        if (RegistryCoordinator.Registry is not ITrConfigRegistry registry) return null;
        return registry.TryGetDelegate(key, out var function) ? function as Func<string, string> : null;
    }

    /// <summary>组合根身份端口（启动期一次；缺省 = 引擎未提供身份，不视为失败）。</summary>
    internal static Func<string, string>? TryVolumeIdentityPort()
        => TryPortByKey("Engine_SurfaceVolumeIdentity");
}

/// <summary>日志端口实现：转发到本工程 ModuleLog 门面。</summary>
internal sealed class WinFormsSurfaceLog : ISurfaceEventLog
{
    /// <summary>单例。</summary>
    internal static readonly WinFormsSurfaceLog Instance = new();

    /// <inheritdoc />
    public void Write(string eventId, object? data)
        => FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(eventId, data);
}

/// <summary>
/// 引擎帧泵（WinForms 适配）：实现单源 = <see cref="SurfaceEngineFramePump"/>（Share.SurfacePaint）。
/// </summary>
internal static class SurfaceFramePump
{
    internal static bool Enabled
    {
        get => SurfaceEngineFramePump.Enabled;
        set => SurfaceEngineFramePump.Enabled = value;
    }

    internal static string Quality
    {
        get => SurfaceEngineFramePump.Quality;
        set => SurfaceEngineFramePump.Quality = value;
    }

    internal static string LastReason => SurfaceEngineFramePump.LastReason;

    internal static System.Drawing.Bitmap? TryFrame(
        Control control, ResolvedMaterial? material, SurfaceLightState? light, string quality,
        UiBackend.SurfaceTextureFrame? backdrop = null, UiBackend.SurfaceGlassSpec? glass = null)
    {
        // 窗口域必填：用控件所属 Form 的稳定标识（与快照/卡片键同源），不再允许空域。
        var form = control.FindForm() ?? control;
        return SurfaceEngineFramePump.TryFrame(
            SurfaceAmbient.ViewportOf(control), material, light, quality,
            SurfaceAmbient.IdOf(form),
            WinFormsSurfacePorts.Engine ?? WinFormsSurfaceEnginePort.Instance, backdrop, glass,
            WinFormsSurfacePorts.Log);
    }

    internal static System.Drawing.Bitmap? TryFrameRaw(
        Control control, System.Collections.Generic.IReadOnlyList<SurfaceDrawItem> items,
        string contentToken, SurfaceLightState? light, string quality, string domain)
        => SurfaceEngineFramePump.TryFrameRaw(
            SurfaceAmbient.ViewportOf(control), items, contentToken, light, quality,
            WinFormsSurfacePorts.Engine ?? WinFormsSurfaceEnginePort.Instance, domain,
            null, WinFormsSurfacePorts.Log);
}

/// <summary>
/// 边框宿主（WinForms 兼容门面）：实现单源 = <see cref="SurfaceFrameEdgePainter"/>（Share.SurfacePaint）。
/// </summary>
public static class SurfaceFrameHost
{
    /// <summary>取可用于边框宿主的描边。</summary>
    public static BorderStroke? EdgeStrokeFor(ResolvedMaterial? material)
        => SurfaceFrameEdgePainter.EdgeStrokeFor(material);

    /// <summary>在控件客户区内绘制 1px 内衬边框。</summary>
    public static bool TryDraw(
        System.Drawing.Graphics graphics,
        System.Drawing.Rectangle bounds,
        SurfaceEdgeMode edgeMode,
        ResolvedMaterial? material,
        float dpi,
        out string? reason)
        => SurfaceFrameEdgePainter.TryDraw(graphics, bounds, edgeMode, material, dpi, out reason);
}
