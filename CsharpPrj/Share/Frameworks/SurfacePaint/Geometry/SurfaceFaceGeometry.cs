#nullable enable

using System;
using System.Drawing;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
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
        var card = SurfaceViewportPixels.Card(viewport, boundsDip);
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
    /// 按卡的 DIP 矩形 + 视口 + 材质层栈 + **轮廓**求面几何。
    /// <para>轮廓为 null 或 <see cref="SurfaceSilhouette.IsRect"/> 时与三参重载逐位相同；
    /// 非矩形轮廓按「越出卡盒的最大像素量」增加外扩（阴影要落在轮廓之外）。</para>
    /// </summary>
    /// <param name="boundsDip">卡在宿主客户区内的矩形（DIP）。</param>
    /// <param name="viewport">窗口视口（DIP→像素的唯一换算依据）。</param>
    /// <param name="material">已解析材质（可空 ⇒ 无外扩）。</param>
    /// <param name="silhouette">轮廓（可空 ⇒ 按矩形处理）。</param>
    public static SurfaceFaceGeometry ForCard(
        Rectangle boundsDip, SurfaceViewport viewport, ResolvedMaterial? material, SurfaceSilhouette? silhouette)
    {
        var rectangular = ForCard(boundsDip, viewport, material);
        var overshoot = SilhouetteOvershootPx(silhouette, rectangular.ContentPx.Size);
        if (overshoot <= 0) return rectangular;

        var pad = rectangular.PadPx + overshoot;
        var card = rectangular.ContentPx.Size;
        return new SurfaceFaceGeometry(
            boundsDip,
            new Rectangle(0, 0, card.Width + pad * 2, card.Height + pad * 2),
            new Rectangle(pad, pad, card.Width, card.Height),
            pad,
            rectangular.OriginXDip,
            rectangular.OriginYDip);
    }

    /// <summary>
    /// 非矩形轮廓越出卡盒的最大像素量（矩形轮廓恒 0，保证迁移前后数值逐位相同）。
    /// <para>轮廓坐标与卡盒同空间：左/上为 0，右/下为卡像素尺寸。</para>
    /// </summary>
    /// <param name="silhouette">轮廓（可空 ⇒ 0）。</param>
    /// <param name="cardPx">卡像素尺寸。</param>
    public static int SilhouetteOvershootPx(SurfaceSilhouette? silhouette, Size cardPx)
    {
        if (silhouette is null || silhouette.IsRect) return 0;

        var bounds = silhouette.Bounds;
        var overshoot = Math.Max(
            Math.Max(-bounds.X, -bounds.Y),
            Math.Max(bounds.Right - cardPx.Width, bounds.Bottom - cardPx.Height));
        return overshoot <= 0 ? 0 : (int)Math.Ceiling(overshoot);
    }

    /// <summary>
    /// 材质层栈 + 轮廓 → 单边外扩（像素）：矩形轮廓与两参重载逐位相同；非矩形叠加越界量。
    /// </summary>
    /// <param name="material">已解析材质（可空 ⇒ 0）。</param>
    /// <param name="scale">DIP → 像素。</param>
    /// <param name="silhouette">轮廓（可空 ⇒ 0）。</param>
    /// <param name="cardPx">卡像素尺寸。</param>
    public static int ComputePadPx(
        ResolvedMaterial? material, float scale, SurfaceSilhouette? silhouette, Size cardPx)
        => ComputePadPx(material, scale) + SilhouetteOvershootPx(silhouette, cardPx);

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
    /// 材质层栈 → 单边**向内**装饰厚度（像素）：取描边 / 内阴影 / 高光环的厚度最大值。
    /// <para>三者画在同一条边带上（都从卡边界向内延伸），故取最大值而不是相加；该值就是内容框
    /// 相对卡矩形至少要让出的距离，否则子控件不透明底会把装饰压住（**正算唯一实现**）。</para>
    /// </summary>
    /// <param name="material">已解析材质（可空 ⇒ 0）。</param>
    /// <param name="scale">DIP → 像素。</param>
    public static int ComputeInsetPx(ResolvedMaterial? material, float scale)
    {
        if (material is null || scale <= 0f) return 0;

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var thickness = 0f;
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Kind is not (LayerPrimitive.Stroke or LayerPrimitive.InnerShadow or LayerPrimitive.Specular))
                continue;

            if (spec.Width > thickness) thickness = spec.Width;
        }

        return thickness <= 0f ? 0 : (int)Math.Ceiling(thickness * scale);
    }

    /// <summary>
    /// 面尺寸 + 卡尺寸 → 单边**面内边距**（整数像素形态，逐轴截断）。
    /// <para>语义仅限「面位图相对控件的外扩」，**不是背板余量**：背板余量随触边裁切逐边不等，
    /// 必须用 <see cref="SurfaceBackdropGeometry.Of"/>（唯一正算入口），不得用本方法反推。</para>
    /// <para>反推只用于「只拿到位图与控件尺寸」的载体侧（贴图/外阴影带/飞行层）；有材质时一律用正算。</para>
    /// </summary>
    /// <param name="facePx">面位图尺寸。</param>
    /// <param name="cardPx">卡（控件）像素尺寸。</param>
    public static Point PadOfFace(Size facePx, Size cardPx) => FacePad(facePx, cardPx);

    /// <summary>面内边距（像素；语义同 <see cref="PadOfFace(Size, Size)"/>，新代码优先用本名避免与背板余量混淆）。</summary>
    /// <param name="facePx">面位图尺寸。</param>
    /// <param name="cardPx">卡（控件）像素尺寸。</param>
    internal static Point FacePad(Size facePx, Size cardPx)
    {
        var pad = FacePad(new SizeF(facePx.Width, facePx.Height), new SizeF(cardPx.Width, cardPx.Height));
        return new Point((int)pad.Width, (int)pad.Height);
    }

    /// <summary>
    /// 面尺寸 + 卡尺寸 → 单边**面内边距**（DIP 形态，**与像素形态共用一个减法实现**；不丢亚像素精度）。
    /// <para>用于「面矩形与卡矩形都是 DIP」的贴图门：先反推 DIP 外扩，再按当前 DIP 比换像素，
    /// 避免在浮点 DIP 上先截断再乘 scale 而引入 1px 级系统偏差。</para>
    /// </summary>
    /// <param name="faceDip">面矩形尺寸（DIP）。</param>
    /// <param name="cardDip">卡（控件）矩形尺寸（DIP）。</param>
    public static SizeF PadOfFace(SizeF faceDip, SizeF cardDip) => FacePad(faceDip, cardDip);

    /// <summary>面内边距（DIP；语义同 <see cref="PadOfFace(SizeF, SizeF)"/>，新代码优先用本名）。</summary>
    /// <param name="faceDip">面矩形尺寸（DIP）。</param>
    /// <param name="cardDip">卡（控件）矩形尺寸（DIP）。</param>
    internal static SizeF FacePad(SizeF faceDip, SizeF cardDip)
        => new(
            Math.Max(0f, (faceDip.Width - cardDip.Width) / 2f),
            Math.Max(0f, (faceDip.Height - cardDip.Height) / 2f));

    /// <summary>
    /// 贴图门的**期望面尺寸**（像素）：把「当前控件像素尺寸」按与组合器**完全相同的取整链**还原成卡像素，
    /// 再加上由卡面自报几何反推的 pad（<see cref="PadOfFace"/>），即「这一拍本应存在的面尺寸」。
    /// <para>取整链与绘制侧对齐：<c>SurfaceViewport.Card</c> 用 <c>Math.Max(1, (int)Math.Round(dip × scale))</c>，
    /// <c>SurfaceFaceGeometry.ForCard</c> 用 <c>card + pad × 2</c>；本方法逐字复刻这两步，故静态（未 resize）时
    /// 结果与面尺寸**精确相等**、残余取整误差为 0，不需要额外容差兜底。</para>
    /// <para>不是「拿旧值校验旧面」：pad 是材质属性、与控件尺寸无关；控件 resize 时面矩形与卡矩形同属上一拍，
    /// 二者之差仍是同一个 pad，而比较的另一侧是**当前**控件像素尺寸——尺寸差就是信号。</para>
    /// <para>不用会话材质正算 pad：合成材质来自 plan 槽表（<c>SurfacePlanBundle.FindMaterial</c>），
    /// 与会话声明的材质不是同一张表；串源会让所有卡被误判成旧面（永久露底色）。</para>
    /// </summary>
    /// <param name="faceDip">卡面自报的面矩形（DIP；含 pad）。</param>
    /// <param name="cardDip">卡面自报的卡矩形（DIP；同一拍采集）。</param>
    /// <param name="currentCardPx">当前控件客户区尺寸（像素）。</param>
    /// <param name="scale">像素 / DIP（= <c>SurfaceViewport.Scale</c>）。</param>
    public static Size ExpectedFaceSizeOfCard(
        RectangleF faceDip, RectangleF cardDip, Size currentCardPx, float scale)
    {
        if (scale <= 0f) return currentCardPx;

        // pad 反推复用唯一减法（DIP 精度，不先截断再乘）。
        var padDip = PadOfFace(faceDip.Size, cardDip.Size);
        return new Size(
            CardPixelsOf(currentCardPx.Width, scale) + 2 * (int)Math.Round(padDip.Width * scale),
            CardPixelsOf(currentCardPx.Height, scale) + 2 * (int)Math.Round(padDip.Height * scale));
    }

    /// <summary>当前控件像素尺寸 → 组合器为这一尺寸分配的卡像素尺寸（与 <c>SurfaceViewport.Card</c> 同一取整链）。</summary>
    /// <param name="cardPx">当前控件像素尺寸。</param>
    /// <param name="scale">像素 / DIP。</param>
    private static int CardPixelsOf(int cardPx, float scale)
    {
        var dip = (int)Math.Round(cardPx / scale);
        return Math.Max(1, (int)Math.Round(dip * scale));
    }

    /// <summary>
    /// 卡面 DIP 矩形 → 窗体客户区失效矩形（像素；**唯一实现**）：原点 Floor、右/下 Ceil，再四边外扩 1px。
    /// <para>为什么外扩 1px：Floor/Ceil 本身已让像素盒成为 DIP 盒的超集，但 GDI+ 抗锯齿会向声明边界外
    /// 溢出不到 1px 的墨；不外扩就会在移动/消失时留下 1px 残边（失效只做并集，不裁剪已画内容）。</para>
    /// <para>取整语义与 <see cref="SurfaceRasterSpace.OriginPx"/>/<see cref="SurfaceRasterSpace.ExtentPx"/> 同源，
    /// 不在调用点另写 <c>Math.Floor/Math.Ceiling</c>。</para>
    /// </summary>
    /// <param name="faceDip">卡面矩形（宿主客户区 DIP；<c>Card.BoundsDip</c> + pad）。</param>
    /// <param name="scale">像素 / DIP（= <c>SurfaceViewport.Scale</c>；≤0 ⇒ 1）。</param>
    public static Rectangle InvalidationPx(RectangleF faceDip, float scale)
    {
        var raster = SurfaceRasterSpace.FromRatio(scale);
        var left = raster.OriginPx(faceDip.X);
        var top = raster.OriginPx(faceDip.Y);
        var right = raster.ExtentPx(faceDip.X + faceDip.Width);
        var bottom = raster.ExtentPx(faceDip.Y + faceDip.Height);
        return Rectangle.FromLTRB(left - 1, top - 1, right + 1, bottom + 1);
    }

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
    /// 面 ↔ 目标矩形的**匹配契约**（贴图门唯一判定入口）：面尺寸是否等于期望、缺口方向与缺口像素、落笔位置。
    /// <para>入参是**目标（控件）矩形**，不是面矩形；期望面尺寸必须由 <see cref="ExpectedFaceSizeOfCard"/>
    /// 用当前控件像素尺寸现算，不得由面自身反推（否则恒 Exact，永远发现不了旧面）。</para>
    /// </summary>
    /// <param name="cardPx">目标（控件）矩形（像素；通常为 (0,0,ClientSize)）。</param>
    /// <param name="facePx">面位图尺寸（像素）。</param>
    /// <param name="expectedFacePx">期望面尺寸（像素；取自 <see cref="ExpectedFaceSizeOfCard"/>）。</param>
    public static SurfaceFaceFit FitOfFace(Rectangle cardPx, Size facePx, Size expectedFacePx)
        => SurfaceFaceFit.Of(cardPx, facePx, expectedFacePx);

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
        => SurfaceRasterMath.BlurRadiusOf(blurDip, scale);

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
        // 取整只走 SurfaceRasterSpace（03 §3.1）：裁片原点与卡原点必须落同一格点，否则模糊后错一格。
        var left = SurfaceRasterSpace.FromRatio((float)scaleX).OriginPx((float)(geometry.OriginXDip - frame.OriginX));
        var top = SurfaceRasterSpace.FromRatio((float)scaleY).OriginPx((float)(geometry.OriginYDip - frame.OriginY));
        var right = SurfaceRasterSpace.FromRatio((float)scaleX).ExtentPx(
            (float)(geometry.OriginXDip - frame.OriginX + geometry.CardDip.Width));
        var bottom = SurfaceRasterSpace.FromRatio((float)scaleY).ExtentPx(
            (float)(geometry.OriginYDip - frame.OriginY + geometry.CardDip.Height));
        return new Rectangle(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    /// <summary>
    /// 裁片 → 卡片区的取样矩形（**唯一实现，逐边**）：卡片在裁片中的位置由 <paramref name="cardInCropPx"/> 直接给出，
    /// 不再假设左右/上下余量相等（触边裁切后裁片原点是实际可用区的左上角，两侧余量天然不等）。
    /// <para>裁片尺寸与卡片位置由 <see cref="SurfaceBackdropGeometry.Of"/> 一次推出；本方法只做交集，
    /// 供仍持有「裁片矩形 + 卡区」的调用点使用。</para>
    /// <para>返回 = 卡片区 ∩ 实际已落笔区 ∩ 裁片区。卡片超出裁片时只返回**有像素的那部分**，
    /// 调用方须用 <paramref name="cardInCropPx"/> 与本返回值的差把落笔目标同步内移，避免把缺失区拉伸进卡面。</para>
    /// </summary>
    /// <param name="cropPx">裁片（背板快照）像素矩形，原点恒为 0,0 或视图在源图内的位置。</param>
    /// <param name="cardInCropPx">卡片矩形在裁片像素坐标中的位置与尺寸（左右/上下可不等）。</param>
    /// <param name="paintedPx">本拍实际落笔矩形（裁片像素坐标；无落笔 ⇒ 传空矩形 = 只按裁片边界夹取）。</param>
    public static Rectangle BackdropInnerSource(Rectangle cropPx, Rectangle cardInCropPx, Rectangle paintedPx)
    {
        var card = Rectangle.Intersect(cardInCropPx, cropPx);
        if (card.Width <= 0 || card.Height <= 0) return Rectangle.Empty;
        if (paintedPx.Width <= 0 || paintedPx.Height <= 0) return card;

        var inner = Rectangle.Intersect(card, paintedPx);
        return inner.Width > 0 && inner.Height > 0 ? inner : Rectangle.Empty;
    }

    /// <summary>
    /// 材质层栈 → 背景模糊外扩（像素）：取所有 backdrop 层模糊支撑半径的最大值（**正算唯一实现**）。
    /// <para>为什么要有外扩：模糊核在裁片边界被 clamp ⇒ 卡边吸卡外色、相邻卡模糊不一致（02 §3.6）。</para>
    /// </summary>
    /// <param name="material">已解析材质（可空 ⇒ 0）。</param>
    /// <param name="scale">DIP → 像素。</param>
    /// <param name="declaredBlurSigma">玻璃声明的模糊 σ（DIP；null ⇒ 用层字面量，仅兼容无选层结论的调用）。</param>
    public static int ComputeBlurMarginPx(ResolvedMaterial? material, float scale, float? declaredBlurSigma = null)
    {
        if (material is null || scale <= 0f) return 0;

        // 有选层结论时只看声明 σ：外扩必须覆盖**实际**卷积核（层字面量可能小于声明值 ⇒ 卡边吸色）。
        if (declaredBlurSigma is { } sigma) return BlurRadiusPx(sigma, scale);

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var margin = 0;
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Kind != LayerPrimitive.Backdrop) continue;

            var candidate = BlurRadiusPx(spec.Blur, scale);
            if (candidate > margin) margin = candidate;
        }

        return margin;
    }

    /// <summary>
    /// 材质层栈 → 背景模糊外扩（像素）：σ 只经唯一入口 <see cref="SurfaceBlurSigma.ResolveDip"/>
    /// 解析（交付口径），不再由调用方自己拼「spec.BlurSigma 还是层字面量」。
    /// </summary>
    /// <param name="material">已解析材质（可空 ⇒ 0）。</param>
    /// <param name="scale">DIP → 像素。</param>
    /// <param name="spec">本帧玻璃规格（null ⇒ 用层声明）。</param>
    public static int ComputeBlurMarginPx(ResolvedMaterial? material, float scale, SurfaceGlassSpec? spec)
    {
        if (material is null || scale <= 0f) return 0;

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var sigma = SurfaceBlurSigma.ResolveDip(
            spec, specs, SurfaceBlurSigmaRead.Delivery);
        return sigma > 0f ? BlurRadiusPx(sigma, scale) : 0;
    }
}
