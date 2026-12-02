#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 背景裁片几何的**唯一真源**：CPU 光栅、引擎 UV 与对拍用例都只经这里求
/// 「卡片在裁片中的位置 / 实际裁片 / 可落笔内区 / 落笔目标」。
/// <para>
/// 口径：裁片 = (卡片 ⊕ 模糊余量) ∩ 源可用区。触边裁切后左右/上下余量天然不等，
/// 因此不再用 <see cref="SurfaceFaceGeometry.PadOfFace"/> 的对称反推求内缩；
/// 裁片尺寸与卡片位置由同一组取整推出，内区与卡区之间不会因两次独立 round 差 1px。
/// </para>
/// </summary>
/// <param name="CardInSource">卡片在源位图坐标系中的矩形（像素）。</param>
/// <param name="ClippedSource">实际裁片在源位图坐标系中的矩形（已与可用区求交）。</param>
/// <param name="CropPx">裁片位图尺寸（卡片像素口径）。</param>
/// <param name="CardInCrop">卡片在裁片位图坐标中的矩形（左上角可为负 = 该侧缺失）。</param>
/// <param name="Inner">卡片 ∩ 裁片（裁片像素坐标；只含有像素的那部分）。</param>
/// <param name="Dest">内区在面位图中的落笔矩形（= 卡内容原点 + 内区相对卡区的偏移）。</param>
public readonly record struct SurfaceBackdropGeometry(
    Rectangle CardInSource,
    Rectangle ClippedSource,
    Size CropPx,
    Rectangle CardInCrop,
    Rectangle Inner,
    Rectangle Dest)
{
    /// <summary>没有任何可采样像素（裁片为空 / 卡片与裁片不相交）。</summary>
    public bool IsEmpty
        => ClippedSource.Width <= 0 || ClippedSource.Height <= 0
           || CropPx.Width <= 0 || CropPx.Height <= 0
           || Inner.Width <= 0 || Inner.Height <= 0;

    /// <summary>
    /// 按卡片的源坐标矩形、源可用区与模糊余量求裁片几何（**唯一正算入口**）。
    /// <para>比例 = 卡片像素 / 卡片源像素；余量在源像素域取 ceil 后参与裁剪，落笔尺寸只在
    /// 「裁片尺寸」这一处取整，<see cref="Inner"/> 恒等于 <see cref="CardInCrop"/> 与裁片求交。</para>
    /// </summary>
    /// <param name="cardPx">卡片像素尺寸（面内容区尺寸）。</param>
    /// <param name="cardInSource">卡片在源位图坐标系中的矩形（像素）。</param>
    /// <param name="sourceBounds">源可用区（源位图坐标系；通常为整张源图或视图 SourceBounds）。</param>
    /// <param name="blurMarginPx">模糊外扩（卡片像素）。</param>
    /// <param name="faceContent">卡片在面位图中的内容矩形（落笔目标以它为原点）。</param>
    public static SurfaceBackdropGeometry Of(
        Size cardPx, Rectangle cardInSource, Rectangle sourceBounds, int blurMarginPx, Rectangle faceContent)
    {
        if (cardPx.Width <= 0 || cardPx.Height <= 0
            || cardInSource.Width <= 0 || cardInSource.Height <= 0
            || sourceBounds.Width <= 0 || sourceBounds.Height <= 0)
        {
            return default;
        }

        var scaleX = (double)cardPx.Width / cardInSource.Width;
        var scaleY = (double)cardPx.Height / cardInSource.Height;
        var marginX = (int)Math.Ceiling(Math.Max(0, blurMarginPx) / scaleX);
        var marginY = (int)Math.Ceiling(Math.Max(0, blurMarginPx) / scaleY);

        var requested = Rectangle.Inflate(cardInSource, marginX, marginY);
        var clipped = Rectangle.Intersect(requested, sourceBounds);
        if (clipped.Width <= 0 || clipped.Height <= 0) return default;

        // 卡片左上角在裁片内的像素偏移（缺失侧为负），以及裁片右/下相对卡片边的余量（缺失侧为负）。
        var left = Round((cardInSource.X - clipped.X) * scaleX);
        var top = Round((cardInSource.Y - clipped.Y) * scaleY);
        var right = Round((clipped.Right - cardInSource.Right) * scaleX);
        var bottom = Round((clipped.Bottom - cardInSource.Bottom) * scaleY);

        // 裁片尺寸由「左偏移 + 卡片宽 + 右余量」一次推出：内区与卡区不再各自取整。
        var cropWidth = Math.Max(1, left + cardPx.Width + right);
        var cropHeight = Math.Max(1, top + cardPx.Height + bottom);
        var crop = new Rectangle(0, 0, cropWidth, cropHeight);
        var cardInCrop = new Rectangle(left, top, cardPx.Width, cardPx.Height);
        var inner = Rectangle.Intersect(cardInCrop, crop);
        if (inner.Width <= 0 || inner.Height <= 0) return default;

        var dest = new Rectangle(
            faceContent.X + (inner.X - cardInCrop.X),
            faceContent.Y + (inner.Y - cardInCrop.Y),
            inner.Width,
            inner.Height);

        return new SurfaceBackdropGeometry(cardInSource, clipped, crop.Size, cardInCrop, inner, dest);
    }

    private static int Round(double value) => (int)Math.Round(value);
}
