#nullable enable

using System;
using System.Drawing;
using System.Globalization;
using Share.Conversation.Rendering.Surface;
using SurfacePaint.Contracts;
using UiBackend;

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

/// <summary>
/// 端口所有权声明（架构事实，不是配置）：设备、复合快照、尺寸权威各归谁。
/// <para>
/// 这三项是"引擎渲染产出 → UI 上屏"链上仅有的三个可持有物；其它状态（像素、回读结果、光场快照）
/// 都是一次交付的载荷，随调用返回、不常驻端口。声明放这里而不是文档里：所有权变更必须改接口，
/// 不能在调用点悄悄转移。
/// </para>
/// </summary>
/// <param name="Device">设备持有者（唯一创建/释放点）。</param>
/// <param name="Composite">整窗复合快照持有者（每个窗口一份）。</param>
/// <param name="SizeAuthority">尺寸/DPI 的裁决者（响应尺寸必须与它协商结果一致）。</param>
public readonly record struct SurfacePortOwnership(
    string Device,
    string Composite,
    string SizeAuthority)
{
    /// <summary>当前唯一装配形态：设备在引擎表面宿主，复合图在窗口，尺寸由端口协商。</summary>
    public static readonly SurfacePortOwnership Surface = new(
        Device: "engine:SurfaceFrameDeviceHost",
        Composite: "window:SurfacePresentHost",
        SizeAuthority: "port:SurfaceFrameFormat");
}

/// <summary>
/// 帧格式（请求/协商结果）：像素尺寸 + 帧 DPI。
/// <para>无效 DPI（≤0）的替代值只在 <see cref="EffectiveDpi"/> 一处；与引擎侧
/// <c>SurfaceFrameScalePolicy.FallbackDpi</c> 同值同义，端口在跨边界前把它归一。</para>
/// </summary>
/// <param name="Width">帧宽（像素）。</param>
/// <param name="Height">帧高（像素）。</param>
/// <param name="Dpi">帧 DPI（≤0 = 未声明）。</param>
public readonly record struct SurfaceFrameFormat(int Width, int Height, int Dpi)
{
    /// <summary>无效 DPI 的替代值（与引擎侧同一口径）。</summary>
    public const int FallbackDpi = 96;

    /// <summary>有效 DPI（≤0 ⇒ <see cref="FallbackDpi"/>）。</summary>
    public int EffectiveDpi => Dpi > 0 ? Dpi : FallbackDpi;

    /// <summary>像素尺寸是否可建目标。</summary>
    public bool IsValid => Width > 0 && Height > 0;

    /// <summary>行字节数（RGBA8）。</summary>
    public int Stride => Width * 4;

    /// <summary>归一化：只修正 DPI 表示，不改尺寸。</summary>
    public SurfaceFrameFormat Normalized() => this with { Dpi = EffectiveDpi };

    /// <summary>形状键（引擎侧形状判据/诊断同口径）。</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{Width}x{Height}@{EffectiveDpi}");
}

/// <summary>设备租约（引擎拥有设备；端口只暴露身份与代数，不交出设备句柄）。</summary>
/// <param name="Driver">驱动类型（Hardware/WARP）。</param>
/// <param name="Adapter">适配器名。</param>
/// <param name="FeatureLevel">特性级别。</param>
/// <param name="WarpFallback">是否 WARP 回退。</param>
/// <param name="Generation">设备重建代数（引擎侧计数）。</param>
public readonly record struct SurfaceDeviceLease(
    string Driver,
    string Adapter,
    string FeatureLevel,
    bool WarpFallback,
    int Generation)
{
    /// <summary>是否已有设备（未建 ⇒ 全空）。</summary>
    public bool HasDevice => Adapter.Length > 0 || Driver.Length > 0;
}

/// <summary>光场采样请求（屏幕 DIP 覆盖区 + 已声明的 look 子集）。</summary>
/// <param name="X">覆盖区左上 X（屏幕 DIP）。</param>
/// <param name="Y">覆盖区左上 Y（屏幕 DIP）。</param>
/// <param name="Width">覆盖区宽（DIP）。</param>
/// <param name="Height">覆盖区高（DIP）。</param>
/// <param name="Look">引擎光 look 子集（声明值；空 = 由引擎派生）。</param>
public readonly record struct SurfaceLightSampleRequest(
    int X, int Y, int Width, int Height, SurfaceLightLook Look);

/// <summary>
/// 引擎表面端口：引擎渲染产出到 UI 上屏的**唯一**跨边界面。
/// <para>
/// 能力面对照（八项）：获取设备 → <see cref="TryDescribeDevice"/>（只暴露租约，创建/释放归引擎）；
/// 建/提交渲染目标、发起回读、收/等回读结果、纹理交接 → <see cref="TryRender"/>（一次调用内完成，
/// 同步 staging 语义）；Present → <see cref="ISurfacePresenter"/>（UI 侧，另一域）；
/// 尺寸与格式协商 → <see cref="TryNegotiate"/>；device-lost → <see cref="TryRecover"/>；
/// 可用性真源 → <see cref="Status"/>（只读引擎自报，端口不另造健康/闸门）。
/// </para>
/// <para>
/// **绕不过去**：实现类不把底层跨边界句柄暴露为任何成员；持有者只有实现类的一个私有字段，
/// 其它代码拿不到类型也拿不到键。新增能力必须改本接口，不能在调用点另找入口。
/// </para>
/// </summary>
public interface ISurfaceEnginePort
{
    /// <summary>
    /// 端口就绪态（结构事实）：<see cref="PortReadiness.Ready"/> 之外不得调用 <see cref="TryRender"/>；
    /// <see cref="PortReadiness.Missing"/> 的端口不得注册为可调用实现。
    /// <para>本属性只回答"这条边界通不通"，不回答"引擎能不能画"——后者是引擎自报，随每次调用带回。</para>
    /// </summary>
    PortStatus Status { get; }

    /// <summary>所有权声明（设备/复合快照/尺寸权威）。</summary>
    SurfacePortOwnership Ownership { get; }

    /// <summary>
    /// 尺寸与格式协商（跨边界前的唯一裁决）：无效尺寸 ⇒ false；有效 ⇒ 归一化后的格式。
    /// <para>调用方**应当**用 <paramref name="granted"/> 构造请求；响应尺寸必须与它一致。</para>
    /// </summary>
    bool TryNegotiate(in SurfaceFrameFormat requested, out SurfaceFrameFormat granted, out string reason);

    /// <summary>
    /// 设备租约（身份 + 代数）。设备由引擎持有并惰性创建；未建 ⇒ false + <c>device-not-created</c>，
    /// 不是"引擎不可用"。
    /// </summary>
    bool TryDescribeDevice(out SurfaceDeviceLease lease, out string reason);

    /// <summary>
    /// 指定尺寸槽的回读容量（每拍允许提交的卡数）。
    /// <para>唯一真源 = 设备侧回读 FIFO 深度。返回 0 表示端口未知/不支持，
    /// 调用方必须回退到自己的声明值（不得把 0 当成「不许提交」）。</para>
    /// </summary>
    int ReadbackCapacityOf(int width, int height, int dpi) => 0;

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

    /// <summary>
    /// 采样一帧光场（与像素同一引擎边界、同一就绪态）。
    /// <para>失败原因码与像素路径同前缀：<c>port-missing</c> / <c>port-parse-null</c> /
    /// <c>port-exception:&lt;Type&gt;</c>，由调用方按前缀映射到自己的降级节奏。</para>
    /// </summary>
    bool TrySampleLight(
        in SurfaceLightSampleRequest request,
        out SurfaceLightFrame? frame,
        out string reason);

    /// <summary>
    /// 显式请求设备恢复（device-lost 的跨边界出口）：引擎释放设备对象图并在下一次渲染重建。
    /// <para>恢复判据（形状变化/显式重置）仍在引擎侧；端口只做唯一转发，不缓存恢复状态。</para>
    /// </summary>
    bool TryRecover(string reason, out string detail);
}

/// <summary>
/// 呈现端口（UI 侧上屏边界）：同一张复合图的三个落笔场景共用一次剪裁与失败分类。
/// <para>
/// 三个方法不是三份实现：尺寸校验、矩形求交、异常收敛都只在实现类的私有 <c>Blit</c> 一处。
/// 调用方只决定"贴哪块、贴到哪"，不再各写一遍 <see cref="Rectangle.Intersect(Rectangle, Rectangle)"/>
/// 与各自的失败出口。
/// </para>
/// </summary>
public interface ISurfacePresenter
{
    /// <summary>整窗：把复合图从原点贴满客户区（超出客户区的部分剪掉）。</summary>
    /// <param name="graphics">窗体绘制面。</param>
    /// <param name="composite">整窗复合图（窗口所有）。</param>
    /// <param name="client">客户区像素尺寸（剪裁上限）。</param>
    /// <param name="reason">失败原因（成功为空）。</param>
    bool TryPresentWindow(Graphics graphics, Bitmap composite, Size client, out string reason);

    /// <summary>控件块：把复合图里的 <paramref name="source"/> 贴到 <paramref name="destination"/>。</summary>
    /// <param name="graphics">控件绘制面。</param>
    /// <param name="composite">整窗复合图（窗口所有）。</param>
    /// <param name="source">源矩形（复合图坐标；可越界，内部求交）。</param>
    /// <param name="destination">目标矩形（控件客户区坐标）。</param>
    /// <param name="client">控件客户区尺寸（剪裁上限）。</param>
    /// <param name="reason">失败原因（成功为空）。</param>
    bool TryPresentRegion(
        Graphics graphics, Bitmap composite, Rectangle source, Rectangle destination, Size client, out string reason);

    /// <summary>求值叠加层：把透明底叠加层整张压到同尺寸目标上（尺寸不一致 ⇒ 拒绝）。</summary>
    /// <param name="graphics">目标位图绘制面（合成模式由调用方决定）。</param>
    /// <param name="overlay">叠加层（账本所有）。</param>
    /// <param name="target">目标尺寸（必须与叠加层一致）。</param>
    /// <param name="reason">失败原因（成功为空）。</param>
    bool TryPresentOverlay(Graphics graphics, Bitmap overlay, Size target, out string reason);
}
