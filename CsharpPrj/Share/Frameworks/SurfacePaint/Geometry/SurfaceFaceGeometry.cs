#nullable enable

using System;
using System.Drawing;
using MathematicalAlgorithms.Lighting;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 卡片面几何的**唯一真源**：CPU 位图分配、引擎渲染目标、贴图偏移、父画布外阴影带、
/// 飞行层与分层裁片全部只读这里，禁止再用「面尺寸 − 控件尺寸」各自反推、或用材质层栈另算一遍外扩。
/// <para>
/// 口径（除标注 DIP 外均为像素）：
/// **面 = 卡 + 2·pad**（pad 是外阴影可达半径，阴影必须落在卡矩形之外）；
/// **内容矩形 = 卡在面内的 (pad, pad) 位置**；
/// **背景 = 按卡的屏幕原点在背景帧里取卡矩形**（与引擎的 Origin/UV 同一口径）。
/// </para>
/// <para>
/// 只有 <see cref="FacePx"/> 与 <see cref="ContentPx"/> 的差就是外扩这一条事实；持有「面尺寸 + 卡尺寸」
/// 的消费方一律走 <see cref="PadOfFace"/>，全仓库只此一处做这个减法。
/// </para>
/// </summary>
/// <param name="CardDip">卡在宿主客户区内的矩形（DIP）。</param>
/// <param name="FacePx">面位图矩形（原点 0,0；宽高 = 卡 + 2·pad）。</param>
/// <param name="ContentPx">卡在面位图内的矩形（(pad, pad, 卡宽, 卡高)）。</param>
/// <param name="PadPx">单边外扩（像素；0 ⇒ 面就是卡）。</param>
/// <param name="OriginXDip">卡左上角的屏幕 X（DIP；背景取样原点）。</param>
/// <param name="OriginYDip">卡左上角的屏幕 Y（DIP）。</param>
public readonly record struct SurfaceFaceGeometry(
    Rectangle CardDip,
    Rectangle FacePx,
    Rectangle ContentPx,
    int PadPx,
    double OriginXDip,
    double OriginYDip)
{
    /// <summary>卡的像素尺寸（= 内容矩形尺寸）。</summary>
    public Size CardPx => ContentPx.Size;

    /// <summary>面是否比卡大（有外阴影外扩）。</summary>
    public bool HasPadding => PadPx > 0;

    /// <summary>按卡的 DIP 矩形 + 视口 + 材质层栈求面几何（**唯一正算入口**）。</summary>
    /// <param name="boundsDip">卡在宿主客户区内的矩形（DIP）。</param>
    /// <param name="viewport">窗口视口（DIP→像素的唯一换算依据）。</param>
    /// <param name="material">已解析材质（可空 ⇒ 无外扩）。</param>
    public static SurfaceFaceGeometry ForCard(
        Rectangle boundsDip, SurfaceViewport viewport, ResolvedMaterial? material)
    {
        var card = viewport.Card(boundsDip);
        var pad = ComputePadPx(material, viewport.Scale);
        return new SurfaceFaceGeometry(
            boundsDip,
            new Rectangle(0, 0, card.Width + pad * 2, card.Height + pad * 2),
            new Rectangle(pad, pad, card.Width, card.Height),
            pad,
            card.OriginXDip,
            card.OriginYDip);
    }

    /// <summary>
    /// 材质层栈 → 单边外扩（像素）：取所有 <see cref="LayerPrimitive.Shadow"/> 层可达半径的最大值，
    /// 再按 <see cref="SurfaceShadowGeometryMath.ToPaddingPixels"/> 换像素（**正算唯一实现**）。
    /// </summary>
    /// <param name="material">已解析材质（可空 ⇒ 0）。</param>
    /// <param name="scale">DIP → 像素。</param>
    public static int ComputePadPx(ResolvedMaterial? material, float scale)
    {
        if (material is null || scale <= 0f) return 0;

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var reach = 0f;
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Kind != LayerPrimitive.Shadow) continue;

            var candidate = SurfaceShadowGeometryMath.ReachDip(spec.Blur, spec.Spread, spec.OffsetX, spec.OffsetY);
            if (candidate > reach) reach = candidate;
        }

        return SurfaceShadowGeometryMath.ToPaddingPixels(reach, scale);
    }

    /// <summary>
    /// 面尺寸 + 卡尺寸 → 单边外扩（**唯一反推实现**）。
    /// <para>反推只用于「只拿到位图与控件尺寸」的载体侧（贴图/外阴影带/飞行层）；有材质时一律用正算。</para>
    /// </summary>
    /// <param name="facePx">面位图尺寸。</param>
    /// <param name="cardPx">卡（控件）像素尺寸。</param>
    public static Point PadOfFace(Size facePx, Size cardPx)
        => new(
            Math.Max(0, (facePx.Width - cardPx.Width) / 2),
            Math.Max(0, (facePx.Height - cardPx.Height) / 2));

    /// <summary>
    /// 整体包围盒（像素；与入参同一坐标系）：**卡（控件）矩形**按阴影外扩逐边放大。
    /// <para>入参是**卡（控件）矩形**，不是面矩形；返回值才是「面矩形」映射到该坐标系后的整体包围盒。</para>
    /// </summary>
    /// <param name="cardPx">卡（控件）矩形（像素）。</param>
    /// <param name="padPx">单边外扩（像素；负数按 0）。</param>
    public static Rectangle OuterBounds(Rectangle cardPx, int padPx)
        => SurfaceShadowBand.FromPad(cardPx, padPx).OuterPx;

    /// <summary>整体包围盒（像素；逐轴外扩）。入参是**卡（控件）矩形**，不是面矩形。</summary>
    /// <param name="cardPx">卡（控件）矩形（像素）。</param>
    /// <param name="padPx">逐轴外扩（像素；负数按 0）。</param>
    public static Rectangle OuterBounds(Rectangle cardPx, Point padPx)
        => SurfaceShadowBand.FromPad(cardPx, padPx).OuterPx;

    /// <summary>
    /// 整体包围盒（像素）：外扩取自**面矩形**尺寸（宽高直接等于面矩形，奇数外扩不被对半截断）。
    /// <para>只用于「拿到的是面位图尺寸」的载体侧（父画布外阴影带）；入参仍是**卡（控件）矩形**。</para>
    /// </summary>
    /// <param name="cardPx">卡（控件）矩形（像素；父/目标坐标）。</param>
    /// <param name="facePx">面矩形尺寸（像素；= 卡 + 2·pad，来自 <see cref="ForCard"/> 或卡面位图）。</param>
    public static Rectangle OuterBoundsOfFace(Rectangle cardPx, Size facePx)
        => SurfaceShadowBand.FromFace(cardPx, facePx).OuterPx;

    /// <summary>
    /// 阴影带（像素；与入参同一坐标系）：整体包围盒挖掉**卡（控件）矩形**——卡内由控件自绘，父画布只补卡外那圈。
    /// <para>入参是**卡（控件）矩形**，不是面矩形；返回的 <see cref="Region"/> 由调用方释放。</para>
    /// </summary>
    /// <param name="cardPx">卡（控件）矩形（像素）。</param>
    /// <param name="padPx">单边外扩（像素；负数按 0）。</param>
    public static Region ShadowBand(Rectangle cardPx, int padPx)
        => SurfaceShadowBand.FromPad(cardPx, padPx).Clip();

    /// <summary>阴影带（像素；逐轴外扩，带宽取最大边）。入参是**卡（控件）矩形**，不是面矩形。</summary>
    /// <param name="cardPx">卡（控件）矩形（像素）。</param>
    /// <param name="padPx">逐轴外扩（像素；负数按 0）。</param>
    public static Region ShadowBand(Rectangle cardPx, Point padPx)
        => SurfaceShadowBand.FromPad(cardPx, padPx).Clip();

    /// <summary>
    /// 阴影带（像素）：外扩取自**面矩形**尺寸；带宽按逐轴外扩的最大边（与父画布外阴影带同一口径）。
    /// <para>入参是**卡（控件）矩形**，不是面矩形；返回的 <see cref="Region"/> 由调用方释放。</para>
    /// </summary>
    /// <param name="cardPx">卡（控件）矩形（像素；父/目标坐标）。</param>
    /// <param name="facePx">面矩形尺寸（像素）。</param>
    public static Region ShadowBandOfFace(Rectangle cardPx, Size facePx)
        => SurfaceShadowBand.FromFace(cardPx, facePx).Clip();

    /// <summary>材质模糊半径（DIP）→ 设备像素：模糊口径的唯一换算（CPU 光栅与引擎计划同源）。</summary>
    /// <param name="blurDip">模糊半径（DIP）。</param>
    /// <param name="scale">DIP → 像素。</param>
    public static int BlurRadiusPx(float blurDip, float scale)
        => (int)Math.Round(Math.Max(0f, blurDip) * (scale > 0f ? scale : 1f));

    /// <summary>
    /// 背景取样矩形（背景图像的像素坐标，未裁剪）：卡屏幕原点 − 帧原点，按帧的 DIP→像素比换算。
    /// <para>与引擎的 Origin/UV 同一口径；调用方按图像边界求交，并按比例把交集放回卡矩形。</para>
    /// </summary>
    /// <param name="geometry">本卡面几何（提供卡 DIP 尺寸与屏幕原点）。</param>
    /// <param name="imagePx">背景图像素尺寸。</param>
    /// <param name="frame">背景帧（Origin/Coverage 是 DIP）。</param>
    public static Rectangle BackdropRequestPixels(
        SurfaceFaceGeometry geometry, Size imagePx, SurfaceTextureFrame frame)
    {
        var scaleX = frame.Coverage.Width > 1e-4f ? imagePx.Width / frame.Coverage.Width : 1.0;
        var scaleY = frame.Coverage.Height > 1e-4f ? imagePx.Height / frame.Coverage.Height : 1.0;
        var x = (int)Math.Round((geometry.OriginXDip - frame.OriginX) * scaleX);
        var y = (int)Math.Round((geometry.OriginYDip - frame.OriginY) * scaleY);
        var width = Math.Max(1, (int)Math.Round(geometry.CardDip.Width * scaleX));
        var height = Math.Max(1, (int)Math.Round(geometry.CardDip.Height * scaleY));
        return new Rectangle(x, y, width, height);
    }
}
