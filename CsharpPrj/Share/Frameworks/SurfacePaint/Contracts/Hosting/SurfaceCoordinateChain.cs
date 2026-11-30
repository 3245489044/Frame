#nullable enable

using System.Drawing;
using MathematicalAlgorithms.Surface;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 四级坐标空间的**唯一链**（L2 §5.3）：<see cref="Screen"/> → <see cref="HostClient"/> →
/// <see cref="SurfaceClient"/> → <see cref="CardLocal"/>。
/// <para>为什么必须显式四级：屏幕 / 宿主客户区 / 控件客户区 / 卡本地是四个不同基准；旧实现把窗体客户区、
/// 父容器客户区与控件 <c>Location</c> 隐式混用，控件挂在嵌套容器时阴影带与裁剪整体偏一个容器偏移。
/// 名字固定后，几何进入 R1 前必须标注所属空间；未标注的几何不得进入布局。</para>
/// <para>单位：本链只搬运 **DIP**（96 基准）。像素只出现在 <c>IPaintPort</c> 边界；
/// px ↔ DIP 的唯一换算出口是 <see cref="UiScale"/>（由
/// <see cref="SurfaceViewport.WidthDip"/> 等属性使用）。本类型**不做任何乘除**，只做原点平移。</para>
/// </summary>
public enum SurfaceCoordinateSpace
{
    /// <summary>虚拟屏幕（DIP；屏幕原点）。</summary>
    Screen = 0,

    /// <summary>宿主客户区（窗体 / 页面；DIP）。</summary>
    HostClient = 1,

    /// <summary>控件客户区（贴图目标 / 页面场切片；DIP）。</summary>
    SurfaceClient = 2,

    /// <summary>卡本地（原点 0,0；面内内容区；DIP）。</summary>
    CardLocal = 3,
}

/// <summary>
/// 四级坐标链的**唯一换算入口**（L2 §5.3）：三个锚点把四个空间钉在同一屏幕 DIP 坐标系里，
/// 任意两级换算 = 两个锚点相减（宽高不变）。
/// <para>等价判据：同一矩形经本链往返换算恒等（纯平移，误差 0 &lt; 0.5 px）；DIP 锚点由
/// <see cref="SurfaceViewport"/> 的双原点直接给出，px→DIP 已在视口构造时按 <c>UiScale</c> 完成。</para>
/// <para>本类型不持有控件 / 位图、不做 IO：载体只把实测原点填进来，换算结果可交给任何载体投影。</para>
/// </summary>
public readonly record struct SurfaceCoordinateChain(
    double HostOriginXDip,
    double HostOriginYDip,
    double SurfaceOriginXDip,
    double SurfaceOriginYDip,
    double CardOriginXDip,
    double CardOriginYDip)
{
    /// <summary>零链（四级重合；测试 / 无宿主载体用）。</summary>
    public static readonly SurfaceCoordinateChain Identity = new(0, 0, 0, 0, 0, 0);

    /// <summary>
    /// 由宿主视口取前三级锚点（卡锚点置 0）。
    /// <para>唯一来源：<see cref="SurfaceViewport.HostOriginXDip"/> 与 <see cref="SurfaceViewport.OriginXDip"/>
    /// （两者都已是屏幕 DIP）；不得再由偏移像素现算第二份原点。</para>
    /// </summary>
    /// <param name="viewport">宿主视口（含双原点，均 DIP）。</param>
    public static SurfaceCoordinateChain FromViewport(SurfaceViewport viewport)
        => new(
            viewport.HostOriginXDip,
            viewport.HostOriginYDip,
            viewport.OriginXDip,
            viewport.OriginYDip,
            0,
            0);

    /// <summary>补上卡锚点：卡矩形在 <see cref="SurfaceCoordinateSpace.SurfaceClient"/> 内的 DIP 原点。</summary>
    /// <param name="cardBoundsDip">卡矩形（SurfaceClient DIP）。</param>
    public SurfaceCoordinateChain WithCard(RectangleF cardBoundsDip)
        => this with { CardOriginXDip = cardBoundsDip.X, CardOriginYDip = cardBoundsDip.Y };

    /// <summary>补上卡锚点（DIP 分量；调用方已持有分量的情形）。</summary>
    /// <param name="xDip">卡原点 X（SurfaceClient DIP）。</param>
    /// <param name="yDip">卡原点 Y（SurfaceClient DIP）。</param>
    public SurfaceCoordinateChain WithCardOrigin(double xDip, double yDip)
        => this with { CardOriginXDip = xDip, CardOriginYDip = yDip };

    /// <summary>某空间在屏幕 DIP 里的原点（**唯一锚点表**）。</summary>
    /// <param name="space">坐标空间。</param>
    public (double X, double Y) OriginInScreen(SurfaceCoordinateSpace space) => space switch
    {
        SurfaceCoordinateSpace.Screen => (0, 0),
        SurfaceCoordinateSpace.HostClient => (HostOriginXDip, HostOriginYDip),
        SurfaceCoordinateSpace.SurfaceClient => (SurfaceOriginXDip, SurfaceOriginYDip),
        SurfaceCoordinateSpace.CardLocal => (
            SurfaceOriginXDip + CardOriginXDip,
            SurfaceOriginYDip + CardOriginYDip),
        _ => (0, 0),
    };

    /// <summary>
    /// 矩形在任意两级空间之间换算（**唯一实现**；只平移原点，宽高不变）。
    /// <para>卡锚点未设置时 <see cref="SurfaceCoordinateSpace.CardLocal"/> 与
    /// <see cref="SurfaceCoordinateSpace.SurfaceClient"/> 重合（卡在控件原点）；需要卡偏移时先用
    /// <see cref="WithCard"/> 补锚点。</para>
    /// </summary>
    /// <param name="rect">源空间矩形（DIP）。</param>
    /// <param name="from">源空间。</param>
    /// <param name="to">目标空间。</param>
    public RectangleF Convert(RectangleF rect, SurfaceCoordinateSpace from, SurfaceCoordinateSpace to)
    {
        if (from == to) return rect;
        var (fromX, fromY) = OriginInScreen(from);
        var (toX, toY) = OriginInScreen(to);
        return new RectangleF(
            (float)(rect.X + fromX - toX),
            (float)(rect.Y + fromY - toY),
            rect.Width,
            rect.Height);
    }
}
