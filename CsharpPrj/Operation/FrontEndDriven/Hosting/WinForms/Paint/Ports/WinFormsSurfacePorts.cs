#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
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
        Engine = SurfaceEnginePort.Instance;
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
/// 引擎表面端口的**唯一**实现：把引擎侧注册函数适配为 <see cref="ISurfaceEnginePort"/>。
/// <para>
/// 边界形态（"绕不过去"）：跨边界句柄只存在于 <see cref="EngineChannel"/>——一个 **private nested** 类型，
/// 由本类的私有静态字段持有；四个引擎键是本类的 <c>private const</c>。因此：
/// ① 其它类型拿不到 <see cref="EngineChannel"/>（类型不可达）；② 其它类型没有键名（无法另开入口）；
/// ③ 本类是 <c>internal sealed</c>（程序集外不可达）；④ 新增能力必须改接口，不能在调用点旁路。
/// </para>
/// <para>
/// 可用性只有一本账：引擎自报是唯一真源，端口**不缓存、不闸门、不判退避**；
/// 端口只登记自己的传输故障（异常/空响应/解析失败）。
/// </para>
/// </summary>
internal sealed class SurfaceEnginePort : ISurfaceEnginePort
{
    /// <summary>单例（注册表寻址无状态）。</summary>
    internal static readonly SurfaceEnginePort Instance = new();

    /// <summary>就绪态复检窗口（毫秒）：注册表可能在装配后变化，但不得每帧寻址。</summary>
    private const int StatusRefreshMs = 5000;

    // 引擎键的唯一出现点：其它类型不持有这些字符串，也就无法绕过本端口另开入口。
    private const string FrameKey = "Engine_SurfaceFrame";
    private const string BatchKey = "Engine_SurfaceFrameBatch";
    private const string LightKey = "Engine_SampleSurfaceLight";
    private const string StatsKey = "Engine_SurfaceFrameStats";
    private const string CapacityKey = "Engine_SurfaceFrameCapacity";
    private const string ResetKey = "Engine_SurfaceFrameReset";
    private const string VolumeIdentityKey = "Engine_SurfaceVolumeIdentity";

    private static readonly object Gate = new();

    /// <summary>跨边界句柄的唯一持有者（private nested ⇒ 其它类型不可达）。</summary>
    private static EngineChannel? _channel;

    /// <summary>端口自己的传输故障（异常/空响应/解析失败）；成功或引擎有自报即清空。</summary>
    private static string _transportFault = string.Empty;

    private static long _checkedAt = long.MinValue / 2;

    /// <summary>一次解析出的引擎函数集（构造后只读）。</summary>
    private sealed class EngineChannel
    {
        internal EngineChannel(
            Func<string, string> frame,
            Func<string, string>? batch,
            Func<int, int, int, int, string, string>? light,
            Func<string>? stats,
            Func<string>? reset,
            Func<string, string>? volumeIdentity,
            Func<string, string>? capacity)
        {
            Frame = frame;
            Batch = batch;
            Light = light;
            Stats = stats;
            Reset = reset;
            VolumeIdentity = volumeIdentity;
            Capacity = capacity;
        }

        internal Func<string, string> Frame { get; }

        internal Func<string, string>? Batch { get; }

        internal Func<int, int, int, int, string, string>? Light { get; }

        internal Func<string>? Stats { get; }

        internal Func<string>? Reset { get; }

        internal Func<string, string>? VolumeIdentity { get; }

        /// <summary>尺寸槽回读容量（输入形状键，输出 <c>{"capacity":n}</c>）。</summary>
        internal Func<string, string>? Capacity { get; }
    }

    /// <inheritdoc />
    public PortStatus Status
    {
        get
        {
            EnsureResolved();
            return BuildStatus();
        }
    }

    /// <inheritdoc />
    public SurfacePortOwnership Ownership => SurfacePortOwnership.Surface;

    /// <summary>按形状缓存的容量（容量是设备常量；不做每拍跨边界查询）。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> CapacityByShape =
        new(StringComparer.Ordinal);

    /// <inheritdoc />
    public int ReadbackCapacityOf(int width, int height, int dpi)
    {
        EnsureResolved();
        var capacityFn = _channel?.Capacity;
        if (capacityFn is null) return 0;

        var key = width + "x" + height + "@" + Math.Max(1, dpi);
        if (CapacityByShape.TryGetValue(key, out var cached)) return cached;

        try
        {
            var json = capacityFn(key);
            if (TryParseCapacity(json, out var capacity) && capacity > 0)
            {
                CapacityByShape[key] = capacity;
                return capacity;
            }
        }
        catch
        {
            // 容量是可选上报：端口异常 ⇒ 返回 0 由调用方回退，不在此制造第二本健康账。
        }

        return 0;
    }

    /// <summary>解析容量响应（<c>{"v":n,"capacity":k}</c>）；缺失/非法 ⇒ false。</summary>
    private static bool TryParseCapacity(string? json, out int capacity)
    {
        capacity = 0;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("capacity", out var value)
                   && value.TryGetInt32(out capacity);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 只回答"这条边界通不通"：未注册 / 有传输故障 / 可调用。
    /// <para>引擎自报 <c>usable=false</c> 不在这里变成 NotReady——那是引擎的事实，由每次调用带回；
    /// 端口再判一次就等于第二本账（旧实现还能把引擎关最长 60s）。</para>
    /// </summary>
    private static PortStatus BuildStatus()
    {
        if (_channel is null)
        {
            return PortStatus.Missing(PortKind.Engine, SurfaceReasonCode.Of(SurfaceReason.PortMissing));
        }

        return string.IsNullOrEmpty(_transportFault)
            ? PortStatus.Ready(PortKind.Engine)
            : PortStatus.NotReady(PortKind.Engine, _transportFault);
    }

    /// <summary>只登记传输故障：有自报（成功或失败都是引擎答过）⇒ 边界是通的。</summary>
    private static void Observe(EngineSelfReport? report, bool succeeded, string reason)
    {
        lock (Gate)
        {
            _transportFault = succeeded || report is not null
                ? string.Empty
                : string.IsNullOrEmpty(reason)
                    ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                    : reason;
        }
    }

    /// <inheritdoc />
    public bool TryNegotiate(in SurfaceFrameFormat requested, out SurfaceFrameFormat granted, out string reason)
    {
        granted = requested.Normalized();
        if (!requested.IsValid)
        {
            reason = "frame-size-invalid";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public bool TryDescribeDevice(out SurfaceDeviceLease lease, out string reason)
    {
        lease = default;
        reason = string.Empty;
        EnsureResolved();

        var stats = _channel?.Stats;
        if (stats is null)
        {
            reason = "device-stats-missing";
            return false;
        }

        try
        {
            return TryReadDevice(stats(), out lease, out reason);
        }
        catch (Exception ex)
        {
            reason = "device-stats-exception:" + ex.GetType().Name;
            return false;
        }
    }

    /// <inheritdoc />
    public bool TryRender(EngineSurfaceRequest request, out EngineSurfaceFrame? frame, out string reason)
    {
        frame = null;
        if (!TryNegotiate(new SurfaceFrameFormat(request.Width, request.Height, request.Dpi),
                out var granted, out reason))
        {
            return false;
        }

        var status = Status;
        var channel = _channel;
        if (!status.IsReady || channel is null)
        {
            reason = string.IsNullOrEmpty(status.Reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : status.Reason;
            return false;
        }

        // 协商结果就是跨边界请求的唯一 DPI 表示（无效 DPI 已归一，与引擎侧同值）。
        var normalized = request.Dpi == granted.Dpi ? request : request with { Dpi = granted.Dpi };
        try
        {
            frame = EngineSurfaceBridge.TryRender(
                channel.Frame, normalized, out reason, out var report, out var invoked);
            // 端口健康只由「真正发起的跨边界调用」驱动：本地校验失败（条目/体积超限）不得改写端口状态。
            if (invoked) Observe(report, frame is not null, reason);
            return frame is not null;
        }
        catch (OperationCanceledException)
        {
            // 取消是宿主意图，不是传输故障：原样上抛（帧泵按「未完成」记账，不触发动网关）。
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
    /// 批量渲染：优先走批量通道（一次调用多卡）；批量函数未注册或任一卡需要格式归一
    /// ⇒ 回落逐卡（逐卡走同一协商，保证两条通道对同一请求结论一致）。
    /// </summary>
    public void TryRenderMany(
        IReadOnlyList<EngineSurfaceRequest> requests,
        EngineSurfaceFrame?[] frames, string[] reasons)
    {
        var status = Status;
        var channel = _channel;
        if (!status.IsReady || channel is null)
        {
            var missing = string.IsNullOrEmpty(status.Reason)
                ? SurfaceReasonCode.Of(SurfaceReason.PortNotReady)
                : status.Reason;
            for (var i = 0; i < requests.Count; i++) reasons[i] = missing;
            return;
        }

        // 格式协商是跨边界前的唯一裁决：只要有一张需要归一/非法，整批退回逐卡（逐卡各自归因）。
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            if (!TryNegotiate(new SurfaceFrameFormat(request.Width, request.Height, request.Dpi),
                    out var granted, out _)
                || granted.Dpi != request.Dpi)
            {
                FallbackPerRequest(requests, frames, reasons, "frame-format-normalized");
                return;
            }
        }

        if (channel.Batch is not null)
        {
            try
            {
                var results = EngineSurfaceBridge.TryRenderMany(
                    channel.Batch, requests, out var batchReasons, out var report, out var invoked);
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
        IReadOnlyList<EngineSurfaceRequest> requests,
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
        // 四步（判定 → 取折叠数 → 折叠行 → 主行）由声明层一次完成；类别=窗口合并（无绕过语义）。
        Share.SurfacePaint.Compat.SurfaceLogEmission.EmitCoalesced(
            Share.SurfacePaint.Compat.SurfaceLogEmission.BatchFallbackKey,
            Share.SurfacePaint.Compat.SurfaceLogEmission.BatchFallbackMs,
            null,
            static (source, _, suppressed) => Share.SurfacePaint.Compat.SurfaceLogEmission.ReportFolded(
                "global", source, suppressed),
            _ => Share.SurfacePaint.Compat.SurfaceCompatLog.Log("engine.batch.fallback", new { reason }));
    }

    /// <inheritdoc />
    public bool TrySampleLight(
        in SurfaceLightSampleRequest request, out SurfaceLightFrame? frame, out string reason)
    {
        frame = null;
        reason = string.Empty;
        EnsureResolved();

        var sample = _channel?.Light;
        if (sample is null)
        {
            // 与像素路径同码：宿主未加载引擎（函数未注册/签名不符）。
            reason = "port-missing";
            return false;
        }

        if (request.Width <= 0 || request.Height <= 0)
        {
            reason = "light-coverage-invalid";
            return false;
        }

        try
        {
            var raw = sample(request.X, request.Y, request.Width, request.Height, request.Look.ToJson());
            frame = SurfaceLightFrameCodec.Parse(raw);
            if (frame is null)
            {
                // 引擎明示不可用（diag）或格式不符：保留原始片段供解析失败定位。
                reason = "port-parse-null:" + Clip(raw, 160);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            reason = "port-exception:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
    }

    /// <inheritdoc />
    public bool TryRecover(string reason, out string detail)
    {
        detail = string.Empty;
        EnsureResolved();

        var reset = _channel?.Reset;
        if (reset is null)
        {
            detail = "recovery-port-missing";
            return false;
        }

        try
        {
            detail = reset() ?? string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            detail = "recovery-exception:" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>解析端口一次（5s 复检）；缺失 ⇒ <see cref="PortReadiness.Missing"/>，不冒充可调用。</summary>
    private static void EnsureResolved()
    {
        var now = Environment.TickCount64;
        if (now - System.Threading.Volatile.Read(ref _checkedAt) < StatusRefreshMs) return;
        lock (Gate)
        {
            if (now - _checkedAt < StatusRefreshMs) return;
            var resolved = TryResolveChannel();
            // 端口换代（重新装配）：上一代的传输故障不得继承。
            if (!ReferenceEquals(resolved?.Frame, _channel?.Frame))
            {
                _transportFault = string.Empty;
                CapacityByShape.Clear();
            }

            _channel = resolved;
            System.Threading.Volatile.Write(ref _checkedAt, now);
        }
    }

    /// <summary>一次解析全部引擎函数（键名只在本类出现）。</summary>
    private static EngineChannel? TryResolveChannel()
    {
        var frame = Resolve<Func<string, string>>(FrameKey);
        if (frame is null) return null;

        return new EngineChannel(
            frame,
            Resolve<Func<string, string>>(BatchKey),
            Resolve<Func<int, int, int, int, string, string>>(LightKey),
            Resolve<Func<string>>(StatsKey),
            Resolve<Func<string>>(ResetKey),
            Resolve<Func<string, string>>(VolumeIdentityKey),
            Resolve<Func<string, string>>(CapacityKey));
    }

    /// <summary>按签名取引擎函数（签名不符 = 未注册，不靠异常表达）。</summary>
    private static T? Resolve<T>(string key) where T : Delegate
    {
        if (RegistryCoordinator.Registry is not ITrConfigRegistry registry) return null;
        return registry.TryGetDelegate(key, out var function) ? function as T : null;
    }

    /// <summary>组合根身份端口（启动期一次；缺省 = 引擎未提供身份，不视为失败）。</summary>
    internal static Func<string, string>? TryVolumeIdentityPort()
    {
        EnsureResolved();
        return _channel?.VolumeIdentity;
    }

    /// <summary>统计响应 → 设备租约（设备块缺失/全空 = 尚未创建设备，不是引擎不可用）。</summary>
    private static bool TryReadDevice(string? json, out SurfaceDeviceLease lease, out string reason)
    {
        lease = default;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            reason = "device-stats-empty";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var generation = root.TryGetProperty("deviceRebuilds", out var rebuilds)
                             && rebuilds.TryGetInt32(out var parsed)
                ? parsed
                : 0;

            if (!root.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Object)
            {
                reason = "device-not-created";
                return false;
            }

            lease = new SurfaceDeviceLease(
                ReadString(device, "driver"),
                ReadString(device, "adapter"),
                ReadString(device, "featureLevel"),
                device.TryGetProperty("warpFallback", out var warp) && warp.ValueKind == JsonValueKind.True,
                generation);
            if (!lease.HasDevice)
            {
                reason = "device-not-created";
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            reason = "device-stats-unreadable";
            return false;
        }
    }

    private static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>诊断用：截断引擎快照，避免一次性日志被整帧 cells 撑爆。</summary>
    private static string Clip(string? value, int limit)
    {
        if (value is null) return "<null>";
        return value.Length <= limit ? value : value.Substring(0, limit) + "...";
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
    {
        // 窗口域必填：用控件所属 Form 的稳定标识（与快照/卡片键同源），不再允许空域。
        var form = control.FindForm() ?? control;
        return SurfaceEngineFramePump.TryFrame(
            SurfaceAmbient.ViewportOf(control), material, light, quality,
            SurfaceAmbient.IdOf(form),
            WinFormsSurfacePorts.Engine ?? SurfaceEnginePort.Instance, backdrop, glass,
            WinFormsSurfacePorts.Log);
    }

    internal static System.Drawing.Bitmap? TryFrameRaw(
        Control control, System.Collections.Generic.IReadOnlyList<SurfaceDrawItem> items,
        string contentToken, SurfaceLightState? light, string quality, string domain)
        => SurfaceEngineFramePump.TryFrameRaw(
            SurfaceAmbient.ViewportOf(control), items, contentToken, light, quality,
            WinFormsSurfacePorts.Engine ?? SurfaceEnginePort.Instance, domain,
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
