#nullable enable

using System;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.Registry;
using Share.SurfacePaint.Engine;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using TConfig;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint;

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

    private static readonly object StatusGate = new();
    private static Func<string, string>? _port;
    private static Func<string, string>? _batchPort;
    private static PortStatus _status = PortStatus.Missing(PortKind.Engine, SurfaceReasonCode.Of(SurfaceReason.PortMissing));
    private static long _checkedAt = long.MinValue / 2;
    private static long _lastBatchFallbackLogMs;

    /// <inheritdoc />
    public PortStatus Status
    {
        get
        {
            EnsureResolved();
            return _status;
        }
    }

    /// <inheritdoc />
    public bool TryRender(EngineSurfaceRequest request, out EngineSurfaceFrame? frame, out string reason)
    {
        frame = null;
        EnsureResolved();
        if (!_status.IsReady || _port is null)
        {
            reason = string.IsNullOrEmpty(_status.Reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : _status.Reason;
            return false;
        }

        try
        {
            frame = EngineSurfaceBridge.TryRender(_port, request, out reason);
            return frame is not null;
        }
        catch (Exception ex)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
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
        EnsureResolved();
        if (!_status.IsReady || _port is null)
        {
            var missing = string.IsNullOrEmpty(_status.Reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : _status.Reason;
            for (var i = 0; i < requests.Count; i++) reasons[i] = missing;
            return;
        }

        if (_batchPort is not null)
        {
            try
            {
                var results = EngineSurfaceBridge.TryRenderMany(_batchPort, requests, out var batchReasons);
                for (var i = 0; i < requests.Count; i++)
                {
                    frames[i] = results[i];
                    reasons[i] = batchReasons[i];
                }

                return;
            }
            catch (Exception ex)
            {
                // 批量通道异常不拖垮整帧：整批退回逐卡（逐卡再各自归因）。
                var reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
                LogBatchFallback(reason);
                for (var i = 0; i < requests.Count; i++) reasons[i] = reason;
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
                        reasons[i] = string.IsNullOrEmpty(singleReason) ? reason : singleReason;
                    }
                }

                return;
            }
        }

        LogBatchFallback("batch-port-missing");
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
                reasons[i] = singleReason;
            }
        }
    }

    /// <summary>批量通道不可用的低频可见化（≥5s 一条，不逐帧刷屏）。</summary>
    private static void LogBatchFallback(string reason)
    {
        var now = Environment.TickCount64;
        if (now - System.Threading.Volatile.Read(ref _lastBatchFallbackLogMs) < 5000) return;
        System.Threading.Volatile.Write(ref _lastBatchFallbackLogMs, now);
        Share.SurfacePaint.Compat.SurfaceCompatLog.Log("engine.batch.fallback", new { reason });
    }

    /// <summary>解析端口一次（5s 复检）；缺失 ⇒ <see cref="PortReadiness.Missing"/>，不冒充可调用。</summary>
    private static void EnsureResolved()
    {
        var now = Environment.TickCount64;
        if (now - System.Threading.Volatile.Read(ref _checkedAt) < StatusRefreshMs) return;
        lock (StatusGate)
        {
            if (now - _checkedAt < StatusRefreshMs) return;
            _port = TryPort(out var port) ? port : null;
            _batchPort = _port is null ? null : TryPortByKey("Engine_SurfaceFrameBatch");
            _status = _port is null
                ? PortStatus.Missing(PortKind.Engine, SurfaceReasonCode.Of(SurfaceReason.PortMissing))
                : PortStatus.Ready(PortKind.Engine);
            System.Threading.Volatile.Write(ref _checkedAt, now);
        }
    }

    private static bool TryPort(out Func<string, string>? port)
    {
        port = null;
        if (RegistryCoordinator.Registry is not ITrConfigRegistry registry) return false;
        if (!registry.TryGetDelegate("Engine_SurfaceFrame", out var function)) return false;
        port = function as Func<string, string>;
        return port is not null;
    }

    private static Func<string, string>? TryPortByKey(string key)
    {
        if (RegistryCoordinator.Registry is not ITrConfigRegistry registry) return null;
        return registry.TryGetDelegate(key, out var function) ? function as Func<string, string> : null;
    }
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
        => SurfaceEngineFramePump.TryFrame(
            SurfaceAmbient.ViewportOf(control), material, light, quality,
            WinFormsSurfacePorts.Engine ?? WinFormsSurfaceEnginePort.Instance, backdrop, glass,
            WinFormsSurfacePorts.Log);

    internal static System.Drawing.Bitmap? TryFrameRaw(
        Control control, System.Collections.Generic.IReadOnlyList<SurfaceDrawItem> items,
        string contentToken, SurfaceLightState? light, string quality)
        => SurfaceEngineFramePump.TryFrameRaw(
            SurfaceAmbient.ViewportOf(control), items, contentToken, light, quality,
            WinFormsSurfacePorts.Engine ?? WinFormsSurfaceEnginePort.Instance, null, WinFormsSurfacePorts.Log);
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
