#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 父画布外阴影带的几何**唯一真源**（像素；坐标 = 卡所在父容器的坐标系）。
/// <para>两个矩形不可混用：<see cref="CardPx"/> 是**控件（卡）矩形**；<see cref="OuterPx"/> 是
/// **面矩形**（卡 + 阴影外扩）映射到同一坐标系后的整体包围盒。</para>
/// <para>裁剪带 = <see cref="CardPx"/> 按 <see cref="BandPadPx"/> 外扩后挖掉 <see cref="CardPx"/>：
/// 卡内由控件自绘，父画布只补卡外那圈，避免双画。</para>
/// <para>为什么必须唯一：宿主外阴影带与失效范围若各写一份外扩公式，表现为「画了带却没失效」或
/// 「失效了但带没画」——两者必须读同一份几何。</para>
/// </summary>
public readonly record struct SurfaceShadowBand
{
    private SurfaceShadowBand(Rectangle cardPx, Rectangle outerPx, int bandPadPx)
    {
        CardPx = cardPx;
        OuterPx = outerPx;
        BandPadPx = bandPadPx;
    }

    /// <summary>卡（控件）矩形——**不是**面矩形。</summary>
    public Rectangle CardPx { get; }

    /// <summary>整体包围盒（像素）：**面矩形**映射到父坐标（原点 = 卡原点 − 外扩，宽高 = 面矩形）。</summary>
    public Rectangle OuterPx { get; }

    /// <summary>裁剪带的两轴统一外扩（像素；= 逐轴外扩的最大边，与卡外那圈同宽）。</summary>
    public int BandPadPx { get; }

    /// <summary>是否有外阴影带（外扩 &gt; 0）。</summary>
    public bool HasBand => BandPadPx > 0;

    /// <summary>按已知单边外扩构造（外盒与裁剪带同口径）。</summary>
    /// <param name="cardPx">卡（控件）矩形（像素）。</param>
    /// <param name="padPx">单边外扩（像素；负数按 0）。</param>
    public static SurfaceShadowBand FromPad(Rectangle cardPx, int padPx)
        => FromPad(cardPx, new Point(padPx, padPx));

    /// <summary>按逐轴外扩构造：外盒逐轴放大，裁剪带取两轴最大边。</summary>
    /// <param name="cardPx">卡（控件）矩形（像素）。</param>
    /// <param name="padPx">逐轴外扩（像素；负数按 0）。</param>
    public static SurfaceShadowBand FromPad(Rectangle cardPx, Point padPx)
    {
        var x = Math.Max(0, padPx.X);
        var y = Math.Max(0, padPx.Y);
        return new SurfaceShadowBand(
            cardPx,
            Rectangle.FromLTRB(cardPx.Left - x, cardPx.Top - y, cardPx.Right + x, cardPx.Bottom + y),
            Math.Max(x, y));
    }

    /// <summary>
    /// 按**面矩形**尺寸构造：原点按 <see cref="SurfaceFaceGeometry.PadOfFace"/> 反推，宽高直接取面矩形。
    /// <para>与 <see cref="FromPad(Rectangle, Point)"/> 的差别只在奇数外扩：这里不对半截断——
    /// 用于「只拿到面位图尺寸」的载体侧（父画布外阴影带）。</para>
    /// </summary>
    /// <param name="cardPx">卡（控件）矩形（像素；父/目标坐标）。</param>
    /// <param name="facePx">面矩形尺寸（像素）。</param>
    public static SurfaceShadowBand FromFace(Rectangle cardPx, Size facePx)
    {
        var pad = SurfaceFaceGeometry.PadOfFace(facePx, cardPx.Size);
        return new SurfaceShadowBand(
            cardPx,
            new Rectangle(cardPx.Left - pad.X, cardPx.Top - pad.Y, facePx.Width, facePx.Height),
            Math.Max(pad.X, pad.Y));
    }

    /// <summary>裁剪区域：整体包围盒挖掉卡矩形（调用方负责释放）。</summary>
    public Region Clip()
    {
        var region = new Region(Rectangle.Inflate(CardPx, BandPadPx, BandPadPx));
        region.Exclude(CardPx);
        return region;
    }
}
