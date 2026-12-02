#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Plan;
using Card.Surface.Contract;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace Share.SurfacePaint.Carrier;

/// <summary>
/// 控件与表面的参与方式（L4 契约，载体无关）：Owned 才允许自建背板，Borrowed 只能向宿主申请 face，
/// Inherited 不写像素，Platform 只记账。
/// </summary>
public enum SurfaceParticipation
{
    /// <summary>自表面：拥有材质层栈与 face（Panel/Button）。</summary>
    Owned = 0,

    /// <summary>借表面：向宿主/整窗合成要 face，不自建背板（TextBox/ListView）。</summary>
    Borrowed = 1,

    /// <summary>继承父面：不拥有表面、不写像素（Label）。</summary>
    Inherited = 2,

    /// <summary>平台面：明确不承诺玻璃（滚动条/系统 chrome）。</summary>
    Platform = 3,
}

/// <summary>参与方式合并（唯一裁决）：同部件多条声明时，任一声明 Owned 即 Owned（自建背板不得被覆盖）。</summary>
public static class SurfaceParticipationRules
{
    /// <summary>合并两条参与方式（非 Owned 一律收敛为 Borrowed，与投影器历史语义一致）。</summary>
    /// <param name="left">声明一。</param>
    /// <param name="right">声明二。</param>
    public static SurfaceParticipation Merge(SurfaceParticipation left, SurfaceParticipation right)
        => left == SurfaceParticipation.Owned || right == SurfaceParticipation.Owned
            ? SurfaceParticipation.Owned
            : SurfaceParticipation.Borrowed;
}

/// <summary>face 形态（L3）：五种形态共享 MaterialId / Step / Revision。</summary>
public enum SurfaceFaceForm
{
    /// <summary>实心面。</summary>
    Solid = 0,

    /// <summary>整窗合成切片。</summary>
    Slice = 1,

    /// <summary>逐控件位图面。</summary>
    Bitmap = 2,

    /// <summary>CSS 令牌面。</summary>
    Css = 3,

    /// <summary>引擎绘制项。</summary>
    GpuItem = 4,
}

/// <summary>像素写者（L4）：Composer 的控件不得再写 BackColor，Property 的控件不得再贴切片。</summary>
public enum SurfaceWriterKind
{
    /// <summary>合成器写像素（切片/位图/GPU 项）。</summary>
    Composer = 0,

    /// <summary>属性通道写像素（BackColor）。</summary>
    Property = 1,

    /// <summary>平台原生写像素。</summary>
    Platform = 2,
}

/// <summary>绘制区（唯一顺序：Underlay → Fill → Sheen → Content → Edge → Overlay）。</summary>
public enum SurfacePaintZone
{
    /// <summary>backdrop 裁剪 + 外阴影。</summary>
    Underlay = 0,

    /// <summary>fill / gradient / texture。</summary>
    Fill = 1,

    /// <summary>specular（全局光）。</summary>
    Sheen = 2,

    /// <summary>文本 / 项 / 字形（适配器唯一可写区）。</summary>
    Content = 3,

    /// <summary>stroke。</summary>
    Edge = 4,

    /// <summary>innerShadow。</summary>
    Overlay = 5,
}

/// <summary>写出口能力：是否接受 alpha（不接受 ⇒ 面必须预合成 A=255）。</summary>
/// <param name="AcceptsAlpha">该出口能否保留声明 alpha。</param>
/// <param name="Reason">能力原因码（空 = 无附加说明）。</param>
public readonly record struct OutletCap(bool AcceptsAlpha, string Reason = "")
{
    /// <summary>显式不支持（alpha 会被压平）。</summary>
    public static OutletCap OpaqueOnly(string reason) => new(false, reason);
}

/// <summary>图元能力：兑现等级 + 是否保真 alpha + 原因码。</summary>
/// <param name="Primitive">图元。</param>
/// <param name="State">兑现等级（<see cref="UiCapabilityLevel"/> 是唯一词表）。</param>
/// <param name="PreservesAlpha">兑现时是否保留声明 alpha。</param>
/// <param name="Reason">能力原因码。</param>
public readonly record struct PrimitiveCap(
    LayerPrimitive Primitive,
    UiCapabilityLevel State,
    bool PreservesAlpha,
    string Reason = "");

/// <summary>
/// 载体能力自述（L1/L2）：唯一能力事实。未登记的出口/图元按 Unsupported 处理（fail-closed）。
/// </summary>
/// <param name="CarrierId">载体 id（唯一键）。</param>
/// <param name="Composition">合成通道。</param>
/// <param name="AlphaMode">上屏 alpha 口径。</param>
/// <param name="SupportsOwnerDraw">是否允许载体自绘。</param>
/// <param name="SupportsGpuComposition">是否存在 GPU 合成面。</param>
/// <param name="SupportsDesktopBackdrop">是否能取到桌面/窗口后方内容。</param>
/// <param name="Outlets">逐出口能力。</param>
/// <param name="Primitives">逐图元能力。</param>
/// <param name="BackdropKinds">可采样的背板来源。</param>
public sealed record CarrierCapabilitySpec(
    string CarrierId,
    SurfaceCompositionMode Composition,
    SurfaceAlphaMode AlphaMode,
    bool SupportsOwnerDraw,
    bool SupportsGpuComposition,
    bool SupportsDesktopBackdrop,
    IReadOnlyDictionary<UiWriteOutlet, OutletCap> Outlets,
    IReadOnlyDictionary<LayerPrimitive, PrimitiveCap> Primitives,
    IReadOnlySet<UiBackdropKind> BackdropKinds)
{
    /// <summary>取出口能力（未登记 ⇒ 不接受 alpha + <c>outlet-unregistered</c>）。</summary>
    /// <param name="outlet">写出口。</param>
    public OutletCap OutletOf(UiWriteOutlet outlet)
        => Outlets.TryGetValue(outlet, out var cap) ? cap : OutletCap.OpaqueOnly(SurfaceCarrierReasons.OutletUnregistered);

    /// <summary>取图元能力（未登记 ⇒ Unsupported）。</summary>
    /// <param name="primitive">图元。</param>
    public PrimitiveCap PrimitiveOf(LayerPrimitive primitive)
        => Primitives.TryGetValue(primitive, out var cap)
            ? cap
            : new PrimitiveCap(primitive, UiCapabilityLevel.Unsupported, false, SurfaceCarrierReasons.PrimitiveUnregistered);
}

/// <summary>窗口作用域键（多窗口命名空间：BackdropField / BlurCache / FaceCache / Viewport 共用）。</summary>
/// <param name="WindowId">窗口标识。</param>
/// <param name="Dpi">窗口 DPI。</param>
/// <param name="WidthPx">客户区宽（物理像素）。</param>
/// <param name="HeightPx">客户区高（物理像素）。</param>
/// <param name="Quality">质量档。</param>
/// <param name="GeometryRevision">几何修订（尺寸/DPI 变化即变）。</param>
public readonly record struct WindowSurfaceKey(
    string WindowId,
    int Dpi,
    int WidthPx,
    int HeightPx,
    string Quality,
    long GeometryRevision)
{
    /// <summary>是否同一窗口（只比 id；DPI/尺寸变化仍是同一窗口，靠修订键失效）。</summary>
    /// <param name="other">另一窗口键。</param>
    public bool SameWindow(in WindowSurfaceKey other)
        => string.Equals(WindowId, other.WindowId, StringComparison.Ordinal);

    /// <summary>键是否可用于取样（窗口标识与像素尺寸都必须成立）。</summary>
    public bool IsValid => !string.IsNullOrEmpty(WindowId) && WidthPx > 0 && HeightPx > 0;
}

/// <summary>像素矩形（载体无关；用作切片源/目标）。</summary>
/// <param name="X">左。</param>
/// <param name="Y">上。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
public readonly record struct SurfaceRectPx(int X, int Y, int Width, int Height)
{
    /// <summary>是否为空矩形。</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// 合成面（L3→L5 的唯一数据边界）：五形态共享 MaterialId / Step / Revision / Window。
/// </summary>
/// <param name="Form">face 形态。</param>
/// <param name="Writer">写者（由 face 决定，载体不得改判）。</param>
/// <param name="Argb">实心色（Solid）。</param>
/// <param name="Pixels">像素（Slice/Bitmap/GpuItem；null ⇒ 载体自行采样）。</param>
/// <param name="Source">源矩形。</param>
/// <param name="Destination">目标矩形。</param>
/// <param name="CssBackground">CSS 背景令牌。</param>
/// <param name="CssBackdropFilter">CSS backdrop-filter 令牌。</param>
/// <param name="MaterialId">材质 id。</param>
/// <param name="Step">回落梯度步。</param>
/// <param name="Revision">修订键。</param>
/// <param name="Window">窗口作用域。</param>
public readonly record struct SurfaceFace(
    SurfaceFaceForm Form,
    SurfaceWriterKind Writer,
    int Argb,
    SurfaceRasterFrame? Pixels,
    SurfaceRectPx Source,
    SurfaceRectPx Destination,
    string CssBackground,
    string CssBackdropFilter,
    string MaterialId,
    SurfaceFallbackStep Step,
    string Revision,
    WindowSurfaceKey Window);

/// <summary>
/// 绘制契约（L4）：参与方式 + 出口 + 写者 + 区序 + 内容归属。
/// </summary>
/// <param name="Participation">参与方式。</param>
/// <param name="Outlet">写出口。</param>
/// <param name="Writer">写者。</param>
/// <param name="Zones">本控件实际参与的区（顺序即绘制顺序）。</param>
/// <param name="Content">内容归属。</param>
/// <param name="OwnsBackColor">是否拥有 BackColor（true 时其他通道不得再写底色）。</param>
/// <param name="EdgeMode">边缘归属。</param>
/// <param name="ComponentId">两载体共用部件 id。</param>
public sealed record SurfacePaintContract(
    SurfaceParticipation Participation,
    UiWriteOutlet Outlet,
    SurfaceWriterKind Writer,
    IReadOnlyList<SurfacePaintZone> Zones,
    SurfaceContentKind Content,
    bool OwnsBackColor,
    SurfaceEdgeMode EdgeMode,
    string ComponentId)
{
    /// <summary>圆角半径（DIP；0 ⇒ 直角）。载体按自身 DPI 换算，不在声明侧写像素。</summary>
    public float CornerRadiusDip { get; init; }

    /// <summary>
    /// 属性面契约（唯一构造点）：只落不透明底色 + 原生文本，圆角留给位图出口。
    /// <para>区序与内容类型在此单点声明，调用方不得各自再写一份常量。</para>
    /// </summary>
    /// <param name="componentId">两载体共用部件 id。</param>
    public static SurfacePaintContract PropertyFace(string componentId)
        => new(
            SurfaceParticipation.Owned,
            UiWriteOutlet.ControlBackColor,
            SurfaceWriterKind.Property,
            new[] { SurfacePaintZone.Fill, SurfacePaintZone.Content },
            SurfaceContentKind.Text,
            OwnsBackColor: true,
            SurfaceEdgeMode.Native,
            componentId);
}

/// <summary>失效范围（载体决定如何落地；<see cref="FlagsAttribute"/> 允许组合）。</summary>
[Flags]
public enum SurfaceInvalidationScope
{
    /// <summary>无失效。</summary>
    None = 0,

    /// <summary>仅本控件内容/状态。</summary>
    Target = 1,

    /// <summary>几何（尺寸/位置/DPI）变化。</summary>
    Geometry = 2,

    /// <summary>背板版本变化。</summary>
    Backdrop = 4,

    /// <summary>材质/主题修订。</summary>
    Material = 8,

    /// <summary>整个窗口。</summary>
    Window = 16,

    /// <summary>全部。</summary>
    All = Target | Geometry | Backdrop | Material | Window,
}

/// <summary>内容画笔（L4）：只画 Content 区，不碰材质/光/缓存。</summary>
public interface ISurfaceContentPainter
{
    /// <summary>在给定绘制面上落内容。</summary>
    /// <param name="context">内容绘制上下文。</param>
    void Paint(in SurfaceContentPaintContext context);
}

/// <summary>内容绘制上下文（只含出口与区域，不含材质解析结果）。</summary>
/// <param name="Graphics">载体绘制面（由适配器传入；生命周期 = 本次调用）。</param>
/// <param name="Bounds">目标区域（像素）。</param>
/// <param name="ComponentId">部件 id。</param>
public readonly record struct SurfaceContentPaintContext(
    object Graphics,
    SurfaceRectPx Bounds,
    string ComponentId);

/// <summary>
/// 载体适配器（L5，文档 §2.4⑨）：只负责能力自述、出口落笔、窗口归属与失效。
/// </summary>
public interface ISurfaceCarrierAdapter
{
    /// <summary>载体 id（与 <see cref="CarrierCapabilitySpec.CarrierId"/> 同值）。</summary>
    string CarrierId { get; }

    /// <summary>能力自述。</summary>
    CarrierCapabilitySpec Capabilities { get; }

    /// <summary>目标所属窗口（无法归属 ⇒ null）。</summary>
    /// <param name="target">载体目标（WinForms: Control）。</param>
    WindowSurfaceKey? WindowOf(object target);

    /// <summary>把一个 face 落到目标上；false ⇒ 原因码，调用方显式降级。</summary>
    /// <param name="face">合成面。</param>
    /// <param name="target">载体目标。</param>
    /// <param name="contract">绘制契约。</param>
    /// <param name="reason">失败/降级原因码。</param>
    bool TryApply(in SurfaceFace face, object target, in SurfacePaintContract contract, out string reason);

    /// <summary>失效目标。</summary>
    /// <param name="target">载体目标。</param>
    /// <param name="scope">失效范围。</param>
    void Invalidate(object target, SurfaceInvalidationScope scope);
}
