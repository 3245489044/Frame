#nullable enable

using System.Drawing;
using MathematicalAlgorithms.Surface;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 宿主视口快照（**载体无关**）：控件客户区 + 所属宿主（窗体/页面）尺寸 + 屏幕原点。
/// <para>载体负责把 Control/WebView 的坐标换算填入本结构；框架层只读，不调用 PointToScreen/FindForm。</para>
/// <para>All dip values are device-independent pixels (96 DPI 基准)。</para>
/// </summary>
/// <param name="Width">控件客户区宽（px）。</param>
/// <param name="Height">控件客户区高（px）。</param>
/// <param name="Dpi">控件设备 DPI。</param>
/// <param name="HostWidth">宿主客户区宽（px；页面场尺寸）。</param>
/// <param name="HostHeight">宿主客户区高（px）。</param>
/// <param name="HostDpi">宿主设备 DPI。</param>
/// <param name="OffsetX">控件在宿主客户区内的 X 偏移（px）。</param>
/// <param name="OffsetY">控件在宿主客户区内的 Y 偏移（px）。</param>
/// <param name="HostOriginXDip">宿主客户区左上角的屏幕 X（DIP）。</param>
/// <param name="HostOriginYDip">宿主客户区左上角的屏幕 Y（DIP）。</param>
/// <param name="OriginXDip">控件客户区左上角的屏幕 X（DIP）。</param>
/// <param name="OriginYDip">控件客户区左上角的屏幕 Y（DIP）。</param>
public readonly record struct SurfaceViewport(
    int Width,
    int Height,
    int Dpi,
    int HostWidth,
    int HostHeight,
    int HostDpi,
    int OffsetX,
    int OffsetY,
    double HostOriginXDip,
    double HostOriginYDip,
    double OriginXDip,
    double OriginYDip)
{
    /// <summary>控件矩形（原点固定在 0,0）。</summary>
    public Rectangle Bounds => new(0, 0, Width, Height);

    /// <summary>控件 DPI 缩放（96 = 1.0；值来自 <see cref="UiScale"/> 唯一出口）。
    /// <para>仅供构造栅格空间与诊断键；DIP↔px 换算一律走 <see cref="UiScale"/> 的方法，**不得**在调用点直接乘除。</para>
    /// </summary>
    public float Scale => UiScale.FromDpi(Dpi).Scale;

    /// <summary>宿主 DPI 缩放（同上：只作事实，不作换算）。</summary>
    public float HostScale => UiScale.FromDpi(HostDpi).Scale;

    /// <summary>
    /// 控件客户区宽（DIP；L2 §5.4 的布局唯一口径）。
    /// <para>px→DIP 只经 <see cref="UiScale"/>；载体与布局不得在调用点再写 <c>px / (dpi/96)</c>。</para>
    /// </summary>
    public double WidthDip => UiScale.FromDpi(Dpi).PxToDip(Width);

    /// <summary>控件客户区高（DIP；布局唯一口径）。</summary>
    public double HeightDip => UiScale.FromDpi(Dpi).PxToDip(Height);

    /// <summary>控件客户区矩形（DIP；原点固定 0,0，等价于 <see cref="Bounds"/> 的 DIP 视图）。</summary>
    public RectangleF BoundsDip => new(0f, 0f, (float)WidthDip, (float)HeightDip);

    /// <summary>宿主客户区宽（DIP）：与控件 DIP 原点同口径，光探针/覆盖区一律取本值。</summary>
    public double HostWidthDip => UiScale.FromDpi(HostDpi).PxToDip(HostWidth);

    /// <summary>宿主客户区高（DIP）。</summary>
    public double HostHeightDip => UiScale.FromDpi(HostDpi).PxToDip(HostHeight);

    /// <summary>空视口（无尺寸 ⇒ 绘制应直接跳过）。</summary>
    public static readonly SurfaceViewport Empty = new(0, 0, 96, 0, 0, 96, 0, 0, 0, 0, 0, 0);

    /// <summary>是否可绘制。</summary>
    public bool IsValid => Width > 0 && Height > 0;

    /// <summary>以指定客户区尺寸重算（宿主尺寸/原点不变）。</summary>
    public SurfaceViewport WithSize(int width, int height)
        => this with { Width = width, Height = height };
}
