#nullable enable

using System;
using System.Drawing;
using Modules.Frameworks.SurfaceFrame;

namespace Share.SurfacePaint.FramePlan.Rasterizers.Gdi;

/// <summary>
/// <see cref="SurfaceDipRect"/> ↔ <see cref="RectangleF"/> 的**唯一转换点**（GDI 执行器专用）。
/// <para>帧计划不携带载体类型；本文件是该适配的唯一实现，执行器与几何计算都必须经这里。</para>
/// </summary>
public static class SurfaceFramePlanGeometry
{
    /// <summary>计划矩形 → GDI 矩形（同一坐标系，不做 DIP→px）。</summary>
    /// <param name="rect">计划矩形（DIP）。</param>
    public static RectangleF ToRectangleF(SurfaceDipRect rect)
        => new(rect.X, rect.Y, rect.Width, rect.Height);

    /// <summary>GDI 矩形 → 计划矩形。</summary>
    /// <param name="rect">GDI 矩形（DIP）。</param>
    public static SurfaceDipRect ToDipRect(RectangleF rect)
        => new(rect.X, rect.Y, rect.Width, rect.Height);

    /// <summary>DIP → 像素（只做乘法，不做取整；取整由载体在落笔前统一决定）。</summary>
    /// <param name="value">DIP 值。</param>
    /// <param name="scale">DIP→px 比例（96 DPI = 1）。</param>
    public static float ToPixels(float value, float scale) => scale > 0f ? value * scale : value;

    /// <summary>按比例缩放计划矩形（DIP → 目标像素坐标）。</summary>
    /// <param name="rect">计划矩形（DIP）。</param>
    /// <param name="scale">DIP→px 比例。</param>
    public static RectangleF ToPixels(SurfaceDipRect rect, float scale)
        => new(ToPixels(rect.X, scale), ToPixels(rect.Y, scale),
            ToPixels(rect.Width, scale), ToPixels(rect.Height, scale));
}
