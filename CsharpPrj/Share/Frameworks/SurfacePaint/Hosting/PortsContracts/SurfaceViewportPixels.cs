#nullable enable

using System;
using System.Drawing;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 卡视口映射（DIP 矩形 → 像素视口）：原 <see cref="SurfaceViewport.Card"/> 的落点。
/// <para>为什么移位：契约层是零依赖 DTO，不能引用栅格空间；DIP↔px 的实现单源在
/// <see cref="SurfaceRasterSpace"/>，故映射放在引用它的一侧。</para>
/// </summary>
public static class SurfaceViewportPixels
{
    /// <summary>卡片视口：DIP 矩形 → 像素视口（宽高/偏移为像素，原点为屏幕 DIP）。</summary>
    /// <param name="viewport">宿主视口（提供 DPI 与宿主原点）。</param>
    /// <param name="boundsDip">卡片在宿主客户区内的矩形（DIP）。</param>
    public static SurfaceViewport Card(SurfaceViewport viewport, Rectangle boundsDip)
    {
        var raster = SurfaceRasterSpace.AtDpi(viewport.Dpi);
        return viewport with
        {
            Width = Math.Max(1, raster.PixelRound(raster.PxOf(boundsDip.Width))),
            Height = Math.Max(1, raster.PixelRound(raster.PxOf(boundsDip.Height))),
            OffsetX = raster.PixelRound(raster.PxOf(boundsDip.X)),
            OffsetY = raster.PixelRound(raster.PxOf(boundsDip.Y)),
            OriginXDip = viewport.HostOriginXDip + boundsDip.X,
            OriginYDip = viewport.HostOriginYDip + boundsDip.Y,
        };
    }
}
