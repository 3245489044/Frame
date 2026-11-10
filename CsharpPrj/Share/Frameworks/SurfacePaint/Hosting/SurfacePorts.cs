#nullable enable

using System;
using System.Drawing;
using Share.Conversation.Rendering.Surface;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Hosting;

/// <summary>宿主提供的一帧背后快照（调用方拥有 Image，用完释放；框架只借用）。</summary>
/// <param name="Image">已裁到控件尺寸的背后快照。</param>
/// <param name="Version">快照版本（0 = 本次无快照；进静态底图缓存键）。</param>
public readonly record struct SurfaceBackdropCapture(Bitmap Image, int Version);

/// <summary>
/// 绘制宿主（每个控件一份实现）：提供视口、失效、属性面与（可选）双缓冲。
/// <para>这是框架与载体之间**唯一**的生命周期契约；框架内不得出现 Control/Form/Timer。</para>
/// </summary>
public interface ISurfaceHost
{
    /// <summary>当前视口快照。</summary>
    SurfaceViewport Viewport { get; }

    /// <summary>请求重绘。</summary>
    void Invalidate();

    /// <summary>把材质面写成宿主可承载的属性（不支持 ⇒ false + 原因，禁静默）。</summary>
    /// <param name="material">已解析材质。</param>
    /// <param name="tintArgb">旧样式 accent 叠加（null = 无）。</param>
    /// <param name="reason">失败原因（可空）。</param>
    bool TryApplyPropertyFace(ResolvedMaterial material, int? tintArgb, out string? reason);

    /// <summary>绘制前的宿主动作（如启用双缓冲）；返回可释放作用域。</summary>
    IDisposable? PrepareSurface();
}

/// <summary>背后快照来源（载体实现；框架只按需索取）。</summary>
public interface ISurfaceBackdropSource
{
    /// <summary>取一帧背后快照（可能命中缓存；失败 ⇒ null 且调用方记账）。</summary>
    /// <param name="viewport">当前控件视口；无效视口实现可返回 null。</param>
    /// <param name="allowCached">
    /// 允许返回节流窗口内的缓存帧（建议值）。唯一实现的窗口级快照受「每窗口 ≤1 次/2s」硬约束，
    /// false 也不能突破节流强制新采集；当前无调用方。
    /// </param>
    /// <remarks>
    /// 借用期契约：返回的 <see cref="SurfaceBackdropCapture.Image"/> 必须是本方法新分配的切片，
    /// 所有权随返回值转移给调用方（调用方负责 Dispose）；实现不得把内部缓存位图直接借出。
    /// 渲染侧只在本帧绘制期间借用，不得缓存该 Image 跨帧。
    /// </remarks>
    SurfaceBackdropCapture? Capture(SurfaceViewport viewport, bool allowCached);
}

/// <summary>运行时光来源（载体实现：屏幕坐标/DPI → 采样）。</summary>
public interface ISurfaceLightSource
{
    /// <summary>解析当前光态（无帧 ⇒ null，载体保持声明值）。</summary>
    SurfaceLightState? Resolve(SurfaceViewport viewport);
}

/// <summary>框架事件日志端口（载体接 ModuleLog；默认空实现）。</summary>
public interface ISurfaceEventLog
{
    /// <summary>写一条结构化事件。</summary>
    void Write(string eventId, object? data);
}

/// <summary>空日志（默认；不产生任何开销）。</summary>
public sealed class NullSurfaceEventLog : ISurfaceEventLog
{
    /// <summary>单例。</summary>
    public static readonly NullSurfaceEventLog Instance = new();

    private NullSurfaceEventLog() { }

    /// <inheritdoc />
    public void Write(string eventId, object? data) { }
}

/// <summary>引擎帧端口（避免框架依赖 Share.Registry/TConfig；载体注入实现）。</summary>
public interface ISurfaceEnginePort
{
    /// <summary>
    /// 端口就绪态（结构事实）：<see cref="PortReadiness.Ready"/> 之外不得调用 <see cref="TryRender"/>；
    /// <see cref="PortReadiness.Missing"/> 的端口不得注册为可调用实现。
    /// </summary>
    PortStatus Status { get; }

    /// <summary>渲染一帧；仅 <see cref="PortStatus.IsReady"/> 下允许调用；失败 ⇒ null 并给出原因码。</summary>
    bool TryRender(
        Engine.EngineSurfaceRequest request,
        out Engine.EngineSurfaceFrame? frame,
        out string reason);

    /// <summary>
    /// 批量渲染（**新增路径**，可关）：<paramref name="frames"/>/<paramref name="reasons"/> 与
    /// <paramref name="requests"/> 同序，失败位为 null + 原因，**单卡失败不影响同批其余卡**。
    /// <para>
    /// 缺省实现逐卡调 <see cref="TryRender"/>（语义完全一致，只是不合并跨边界调用）；
    /// 载体若能一次调用多卡（<c>Engine_SurfaceFrameBatch</c>）应覆盖本方法。
    /// </para>
    /// </summary>
    void TryRenderMany(
        IReadOnlyList<Engine.EngineSurfaceRequest> requests,
        Engine.EngineSurfaceFrame?[] frames,
        string[] reasons)
    {
        for (var i = 0; i < requests.Count; i++)
        {
            TryRender(requests[i], out frames[i], out reasons[i]);
        }
    }
}
