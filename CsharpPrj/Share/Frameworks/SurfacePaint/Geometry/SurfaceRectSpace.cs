#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 矩形所在的坐标空间（**载体侧像素投影**；同一像素度量，DPI 换算不在此处）。
/// <para>与 L2 四级链（<c>Screen → HostClient → SurfaceClient → CardLocal</c>，DIP）的关系：
/// <see cref="FormClient"/> = <c>HostClient</c>、<see cref="CardLocal"/> = <c>CardLocal</c>；
/// <see cref="ParentClient"/> 是载体专属的第 5 个像素空间（外阴影带 / 裁剪），不在四级链上。
/// 需要跨屏幕 / 宿主 / 控件换算时走 <see cref="SurfaceCoordinateChain"/>，不要在此新增级别。</para>
/// </summary>
public enum SurfaceRectSpaceKind
{
    /// <summary>控件客户区（原点固定 0,0；贴图目标 / 面内内容区的坐标系）。</summary>
    CardLocal = 0,

    /// <summary>控件的直接父容器客户区（外阴影带 / 裁剪 / 失效范围落笔的坐标系）。</summary>
    ParentClient = 1,

    /// <summary>窗口（窗体）客户区（卡片采集 `BoundsDip` 与页场切片的坐标系）。</summary>
    FormClient = 2,
}

/// <summary>
/// 三个矩形坐标空间的**唯一换算入口**（卡本地 / 父客户区 / 窗体客户区）。
/// <para>为什么必须唯一：采集与贴图用控件客户区尺寸，父画布外阴影带与失效却曾用
/// <c>child.Left/Top/Width/Height</c>（父容器局部坐标 + **非客户区**尺寸），而卡片 DIP 矩形是
/// <c>form.PointToClient(control.PointToScreen(Empty))</c>（窗体客户区坐标 + **客户区**尺寸）。
/// 三套口径在窗体直属层级恰好相等，一旦控件挂在嵌套容器（SplitContainer 的 Panel、分组面板）里，
/// 阴影带就整体偏一个容器偏移量，且对带滚动条/边框的控件多出非客户区宽度——表现为「彩环只出现在
/// 左/下侧」「右侧阴影整体外移」。换算散落在各处时无法保证同源，故收进本类型。</para>
/// <para>实现：每个空间在「窗体客户区」里都有一个原点（像素），任意两个空间之间只差这两个原点的偏移：
/// <see cref="SurfaceRectSpaceKind.FormClient"/> ⇒ 0,0；<see cref="SurfaceRectSpaceKind.CardLocal"/> ⇒ 控件在窗体客户区内的原点；
/// <see cref="SurfaceRectSpaceKind.ParentClient"/> ⇒ 父容器客户区在窗体客户区内的原点
/// （= 控件窗体原点 − 控件父坐标原点）。因此三种转换共用一处减法。</para>
/// <para>本类型只搬运像素，不做缩放：DIP ↔ 像素的换算仍只有 <see cref="SurfaceViewport.Card"/> 与采集侧
/// 的 <c>BoundsDip</c> 换算两处（各按自己的 DPI 口径），不得在此再乘一次 scale。</para>
/// </summary>
public readonly record struct SurfaceRectSpace
{
    /// <summary>构造换算空间。</summary>
    /// <param name="cardOriginInParent">
    /// 控件**客户区**原点在父容器客户区内的坐标（像素）。
    /// <para>取 <c>parent.PointToClient(control.PointToScreen(Point.Empty))</c>，**不是** <c>Control.Location</c>：
    /// 后者是窗口（非客户区）原点，带边框/滚动条的控件两者相差非客户区宽度——用错会让阴影带整体偏移。</para>
    /// </param>
    /// <param name="cardOriginInForm">控件客户区原点在窗体客户区内的坐标（像素；<c>form.PointToClient(control.PointToScreen(Point.Empty))</c>）。</param>
    public SurfaceRectSpace(Point cardOriginInParent, Point cardOriginInForm)
    {
        CardOriginInParent = cardOriginInParent;
        CardOriginInForm = cardOriginInForm;
    }

    /// <summary>控件**客户区**原点在父容器客户区内的坐标（像素；不是 <c>Control.Location</c>）。</summary>
    public Point CardOriginInParent { get; }

    /// <summary>控件客户区原点在窗体客户区内的坐标（像素）。</summary>
    public Point CardOriginInForm { get; }

    /// <summary>
    /// 像素 / DIP 比（= <c>SurfaceViewport.Scale</c>；同一控件 DPI 口径）。
    /// <para>三个空间共用同一像素度量，换算本身不需要它；只在「像素矩形要与 DIP 侧事实（如卡面自报的
    /// <c>FaceBoundsDip</c>）对齐」时才读本值，避免调用点各自再算一次 DPI 比。</para>
    /// <para>默认 1（96 DPI / 无宿主载体）。</para>
    /// </summary>
    public float Scale { get; init; } = 1f;

    /// <summary>零偏移（三层重合；测试/无宿主载体用）。</summary>
    public static readonly SurfaceRectSpace Identity = new(Point.Empty, Point.Empty);

    /// <summary>某空间在窗体客户区里的原点（像素）。</summary>
    /// <param name="space">坐标空间。</param>
    public Point OriginInForm(SurfaceRectSpaceKind space) => space switch
    {
        SurfaceRectSpaceKind.CardLocal => CardOriginInForm,
        SurfaceRectSpaceKind.ParentClient => new Point(
            CardOriginInForm.X - CardOriginInParent.X,
            CardOriginInForm.Y - CardOriginInParent.Y),
        SurfaceRectSpaceKind.FormClient => Point.Empty,
        _ => Point.Empty,
    };

    /// <summary>矩形在三个空间之间换算（**唯一实现**；宽高不变，只平移原点）。</summary>
    /// <param name="rect">源空间矩形（像素）。</param>
    /// <param name="from">源空间。</param>
    /// <param name="to">目标空间。</param>
    public Rectangle Convert(Rectangle rect, SurfaceRectSpaceKind from, SurfaceRectSpaceKind to)
    {
        if (from == to) return rect;
        var origin = OriginInForm(from);
        var target = OriginInForm(to);
        return new Rectangle(
            rect.X + origin.X - target.X, rect.Y + origin.Y - target.Y, rect.Width, rect.Height);
    }

    /// <summary>卡本地客户区矩形（原点 0,0）→ 父容器客户区（外阴影带 / 裁剪 / 失效范围的统一取值）。</summary>
    /// <param name="clientPx">控件客户区尺寸（像素；调用方取 <c>ClientSize</c>，不是 <c>Size</c>）。</param>
    public Rectangle CardInParent(Size clientPx) => new(CardOriginInParent, clientPx);

    /// <summary>卡本地客户区矩形（原点 0,0）→ 窗体客户区（采集 `BoundsDip` 的统一取值）。</summary>
    /// <param name="clientPx">控件客户区尺寸（像素）。</param>
    public Rectangle CardInForm(Size clientPx) => new(CardOriginInForm, clientPx);
}
