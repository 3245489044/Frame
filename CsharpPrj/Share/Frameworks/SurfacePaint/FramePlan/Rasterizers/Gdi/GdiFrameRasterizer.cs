#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using Modules.Frameworks.SurfaceFrame;
using Share.SurfacePaint.Blur;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Raster;

namespace Share.SurfacePaint.FramePlan.Rasterizers.Gdi;

/// <summary>
/// GDI 执行器目标（载体细节）：像素坐标面矩形 + 背板快照 + DIP→px 比例。
/// <para>坐标一律是目标位图像素；计划里的 DIP 值由执行器按 <see cref="Scale"/> 换算（唯一换算点）。</para>
/// </summary>
/// <param name="Graphics">目标画布（调用方负责生命周期）。</param>
/// <param name="BoundsPx">面内容矩形（位图像素）。</param>
/// <param name="Backdrop">背板快照（可空；Blur/Image 的唯一来源）。</param>
/// <param name="Scale">DIP→px 比例（96 DPI = 1）。</param>
/// <param name="SourceRect">背板取样矩形（像素；null ⇒ 整图映射到 bounds）。</param>
/// <param name="DestRect">背板落笔矩形（像素；null ⇒ 用 <paramref name="BoundsPx"/>）。裁片不对称时由调用方给出有像素的子区。</param>
public sealed record GdiFrameTarget(
    Graphics Graphics, RectangleF BoundsPx, Image? Backdrop, float Scale,
    RectangleF? SourceRect = null, RectangleF? DestRect = null)
{
    /// <summary>统一背板决策；外部直调默认 Sampled，生产 CPU 路径必须传入文档结论。</summary>
    public SurfaceBackdropDecision BackdropDecision { get; init; } = SurfaceBackdropDecision.Sampled;
}

/// <summary>
/// GDI 执行器（**唯一允许在本路径使用 System.Drawing 的新执行器**）：step → GDI+ 原语。
/// <para>本类不判材质/档位/能力；未映射算子回传问题码（禁静默丢步）。</para>
/// </summary>
public sealed class GdiFrameRasterizer : ISurfaceFrameRasterizer<GdiFrameTarget>
{
    /// <inheritdoc />
    public SurfaceFrameRasterResult Rasterize(GdiFrameTarget target, SurfaceFaceDrawPlan face)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(face);
        if (target.Graphics is null || face.Steps.Count == 0) return SurfaceFrameRasterResult.Empty;

        var issues = new List<string>();
        var painted = 0;
        var delegated = 0;
        var smoothing = target.Graphics.SmoothingMode;
        target.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            for (var i = 0; i < face.Steps.Count; i++)
            {
                var route = SurfaceStepRouter.Route(face.Steps[i]);
                if (route is SurfaceStepRoute.DelegateBorder or SurfaceStepRoute.DelegateTexture)
                {
                    issues.Add(SurfaceStepRouter.DelegationIssue(face.Steps[i]));
                    delegated++;
                    continue;
                }

                if (Paint(target, face, face.Steps[i], issues)) painted++;
            }
        }
        finally
        {
            target.Graphics.SmoothingMode = smoothing;
        }

        return SurfaceFrameRasterResult.Of(
            painted, face.Steps.Count - painted - delegated, issues, delegated);
    }

    private static bool Paint(
        GdiFrameTarget target, SurfaceFaceDrawPlan face, SurfaceDrawStep step, List<string> issues)
    {
        var route = SurfaceStepRouter.Route(step);
        if (route is SurfaceStepRoute.DelegateBorder or SurfaceStepRoute.DelegateTexture)
        {
            issues.Add(SurfaceStepRouter.DelegationIssue(step));
            return false;
        }

        if (route == SurfaceStepRoute.Unsupported)
        {
            issues.Add(SurfaceStepRouter.DelegationIssue(step));
            return false;
        }

        var bounds = target.BoundsPx;
        var radius = face.RadiusDip * target.Scale;
        var p = step.Params;

        switch (step.Op)
        {
            case SurfaceDrawOp.Fill:
                using (var path = RoundedPath(bounds, radius))
                using (var brush = FillBrush(bounds, p))
                {
                    if (brush is null) { issues.Add("op-unmapped:Fill:no-color"); return false; }
                    target.Graphics.FillPath(brush, path);
                }
                return true;

            case SurfaceDrawOp.Stroke:
            {
                if (!TryColor(p, step.Opacity, out var color)) { issues.Add("op-unmapped:Stroke:no-color"); return false; }
                var width = Math.Max(1f, (p.WidthDip ?? 1f) * target.Scale);
                using var pen = new Pen(color, width) { LineJoin = LineJoin.Round };
                using var path = RoundedPath(Deflate(bounds, width / 2f), Math.Max(0f, radius - width / 2f));
                target.Graphics.DrawPath(pen, path);
                return true;
            }

            case SurfaceDrawOp.InnerShadow:
            {
                if (!TryColor(p, step.Opacity, out var color)) { issues.Add("op-unmapped:InnerShadow:no-color"); return false; }
                var width = Math.Max(1f, (p.WidthDip ?? 1f) * target.Scale);
                using var path = RoundedPath(bounds, radius);
                var clip = target.Graphics.Save();
                try
                {
                    target.Graphics.SetClip(path);
                    using var pen = new Pen(color, width) { LineJoin = LineJoin.Round };
                    using var inner = RoundedPath(Deflate(bounds, width / 2f), Math.Max(0f, radius - width / 2f));
                    target.Graphics.DrawPath(pen, inner);
                }
                finally
                {
                    target.Graphics.Restore(clip);
                }
                return true;
            }

            case SurfaceDrawOp.OuterShadow:
            {
                if (!TryColor(p, step.Opacity, out var color)) { issues.Add("op-unmapped:OuterShadow:no-color"); return false; }
                var spread = (p.SpreadDip ?? 0f) * target.Scale;
                var shadow = new RectangleF(
                    bounds.X + (p.OffsetXDip ?? 0f) * target.Scale - spread,
                    bounds.Y + (p.OffsetYDip ?? 0f) * target.Scale - spread,
                    bounds.Width + spread * 2f, bounds.Height + spread * 2f);
                using var path = RoundedPath(shadow, Math.Max(0f, radius + spread));

                // GDI 外阴影：BlurSigmaDip 必须参与落笔（旧实现只 FillPath ⇒ 大半径影退化成硬边色板）。
                // 做法 = 掩膜位图（形状 × 模糊，进程内按结构键复用）→ 贴回；只处理影区域，不整窗模糊。
                var blurPx = SurfaceFaceGeometry.BlurRadiusPx(p.BlurSigmaDip ?? 0f, target.Scale);
                if (blurPx < 1f)
                {
                    using var brush = new SolidBrush(color);
                    target.Graphics.FillPath(brush, path);
                    return true;
                }

                var pad = blurPx * 2f;
                var region = Rectangle.Intersect(
                    Rectangle.Ceiling(RectangleF.Inflate(shadow, pad, pad)),
                    Rectangle.Round(target.Graphics.ClipBounds));
                if (region.Width <= 0 || region.Height <= 0) return false;

                // 掩膜 = 形状 × 模糊；键只含结构事实（尺寸/圆角/模糊/颜色），同规格阴影复用同一张。
                var maskKey = new SurfaceMaskCache.SurfaceMaskKey(
                    region.Width,
                    region.Height,
                    (int)Math.Round(Math.Max(0f, radius + spread)),
                    blurPx,
                    color.ToArgb());
                var mask = SurfaceMaskCache.Get(maskKey, () =>
                {
                    var layer = new Bitmap(region.Width, region.Height);
                    try
                    {
                        using var layerGraphics = Graphics.FromImage(layer);
                        layerGraphics.SmoothingMode = SmoothingMode.AntiAlias;
                        layerGraphics.TranslateTransform(-region.X, -region.Y);
                        using var brush = new SolidBrush(color);
                        layerGraphics.FillPath(brush, path);
                    }
                    catch
                    {
                        layer.Dispose();
                        throw;
                    }

                    var blurred = SurfaceRaster.Blur(layer, blurPx);
                    layer.Dispose();
                    return blurred;
                });

                target.Graphics.DrawImageUnscaled(mask, region.Location);
                return true;
            }

            case SurfaceDrawOp.Tint:
            {
                if (string.Equals(p.Mode, "spot", StringComparison.Ordinal))
                {
                    return PaintSpot(target, step, bounds, radius);
                }

                if (string.Equals(p.Mode, "inner", StringComparison.Ordinal))
                {
                    if (!TryColor(p, step.Opacity, out var ringColor))
                    {
                        issues.Add("op-unmapped:Tint:no-color");
                        return false;
                    }

                    var ringWidth = Math.Max(1f, (p.WidthDip ?? 1f) * target.Scale);
                    using var ringPath = RoundedPath(Deflate(bounds, ringWidth), Math.Max(0f, radius - ringWidth));
                    using var pen = new Pen(ringColor, ringWidth) { LineJoin = LineJoin.Round };
                    target.Graphics.DrawPath(pen, ringPath);
                    return true;
                }

                // band / edge：按 AngleDeg 的受光方向渐变（不再整面平涂）。specular 的受光角由计划携带。
                if (string.Equals(p.Mode, "band", StringComparison.Ordinal)
                    || string.Equals(p.Mode, "edge", StringComparison.Ordinal)
                    || string.Equals(p.Mode, "spectral", StringComparison.Ordinal))
                {
                    return PaintBand(target, step, bounds, radius, issues);
                }

                if (!TryColor(p, step.Opacity, out var color)) { issues.Add("op-unmapped:Tint:no-color"); return false; }
                using var path = RoundedPath(bounds, radius);
                using var brush = new SolidBrush(color);
                target.Graphics.FillPath(brush, path);
                return true;
            }

            case SurfaceDrawOp.Overlay:
            {
                if (!TryColor(p, step.Opacity, out var color)) { issues.Add("op-unmapped:Overlay:no-color"); return false; }
                using var brush = new SolidBrush(color);
                target.Graphics.FillRectangle(brush, bounds);
                return true;
            }

            case SurfaceDrawOp.Blur:
                return PaintBlurred(target, step, bounds, radius, issues);

            case SurfaceDrawOp.Image:
                return PaintImage(target, step, bounds, radius, issues);

            default:
                issues.Add("op-unmapped:" + SurfaceDrawOpVocabulary.CanonicalName(step.Op));
                return false;
        }
    }

    private static bool PaintBlurred(
        GdiFrameTarget target, SurfaceDrawStep step, RectangleF bounds, float radius, List<string> issues)
    {
        if (target.BackdropDecision != SurfaceBackdropDecision.Sampled || target.Backdrop is not { } source)
        {
            issues.Add(target.BackdropDecision == SurfaceBackdropDecision.Sampled
                ? "op-unmapped:Blur:no-backdrop"
                : "backdrop-decision:" + target.BackdropDecision);
            return false;
        }

        // 准入（唯一闸门）：σ 上限 + 像素量上限；拒绝时带原因，不把病态背板拖进整窗模糊。
        if (!SurfaceBlurAdmission.TryAdmit(
                source.Width, source.Height, step.Params.BlurSigmaDip ?? 0f, target.Scale,
                out var admittedSigmaDip, out var admitReason))
        {
            issues.Add("blur-denied:" + admitReason);
            return false;
        }

        // σ→半径的唯一换算 = SurfaceFaceGeometry.BlurRadiusPx（四舍五入）；执行器不自己写 sigma×scale。
        var sigma = SurfaceFaceGeometry.BlurRadiusPx(admittedSigmaDip, target.Scale);
        using var blurred = SurfaceRaster.Blur(source, sigma);
        using var path = RoundedPath(bounds, radius);
        var sourceRect = target.SourceRect ?? new RectangleF(0f, 0f, source.Width, source.Height);
        // 落笔目标默认 = 卡内容区；不对称裁片（裁片原点偏向一侧）时由调用方给出**有像素的那部分**，
        // 与 sourceRect 同比例内移，避免把缺失区拉伸进卡面。
        var destRect = target.DestRect ?? bounds;
        var state = target.Graphics.Save();
        try
        {
            target.Graphics.SetClip(path);
            DrawClamped(target.Graphics, blurred, sourceRect, destRect, bounds);
        }
        finally
        {
            target.Graphics.Restore(state);
        }

        return true;
    }

    /// <summary>受光带：按计划携带的受光角做线性渐变（非整面平涂；执行器不判材质/档位）。</summary>
    private static bool PaintBand(
        GdiFrameTarget target, SurfaceDrawStep step, RectangleF bounds, float radius, List<string> issues)
    {
        if (!TryColor(step.Params, step.Opacity, out var color))
        {
            issues.Add("op-unmapped:Tint:no-color");
            return false;
        }

        using var path = RoundedPath(bounds, radius);
        using var brush = new LinearGradientBrush(bounds, color, Color.Transparent, step.Params.AngleDeg ?? 90f);
        var state = target.Graphics.Save();
        try
        {
            target.Graphics.SetClip(path);
            target.Graphics.FillRectangle(brush, bounds);
        }
        finally
        {
            target.Graphics.Restore(state);
        }

        return true;
    }

    private static bool PaintImage(
        GdiFrameTarget target, SurfaceDrawStep step, RectangleF bounds, float radius, List<string> issues)
    {
        if (target.Backdrop is not { } source)
        {
            issues.Add("op-unmapped:Image:no-source");
            return false;
        }

        using var path = RoundedPath(bounds, radius);
        var sourceRect = target.SourceRect ?? new RectangleF(0f, 0f, source.Width, source.Height);
        var destRect = target.DestRect ?? bounds;
        var state = target.Graphics.Save();
        try
        {
            target.Graphics.SetClip(path);
            DrawClamped(target.Graphics, source, sourceRect, destRect, bounds);
        }
        finally
        {
            target.Graphics.Restore(state);
        }

        return true;
    }

    /// <summary>
    /// 把源按 <paramref name="sourceRect"/> 落到 <paramref name="destRect"/>，缺失区按**边缘 clamp** 补齐。
    /// <para>GPU 采样器在 UV 越界时 clamp 到纹理边缘；CPU 旧实现缺失区留透明，部分出窗时两条路径观感不同。
    /// 这里用 1px 边缘条/角点重复补齐，与采样器 clamp 同一行为。</para>
    /// </summary>
    private static void DrawClamped(
        Graphics graphics, Image source, RectangleF sourceRect, RectangleF destRect, RectangleF fullRect)
    {
        graphics.DrawImage(source, destRect, sourceRect, GraphicsUnit.Pixel);
        if (destRect == fullRect) return;

        var src = Rectangle.Round(sourceRect);
        var dst = Rectangle.Round(destRect);
        var full = Rectangle.Round(fullRect);
        if (src.Width <= 0 || src.Height <= 0 || dst.Width <= 0 || dst.Height <= 0) return;

        // 四边（只覆盖内区的高/宽，避免与角点重复）。
        if (dst.Left > full.Left)
            graphics.DrawImage(source, new Rectangle(full.Left, dst.Top, dst.Left - full.Left, dst.Height),
                src.Left, src.Top, 1, src.Height, GraphicsUnit.Pixel);
        if (dst.Right < full.Right)
            graphics.DrawImage(source, new Rectangle(dst.Right, dst.Top, full.Right - dst.Right, dst.Height),
                src.Right - 1, src.Top, 1, src.Height, GraphicsUnit.Pixel);
        if (dst.Top > full.Top)
            graphics.DrawImage(source, new Rectangle(dst.Left, full.Top, dst.Width, dst.Top - full.Top),
                src.Left, src.Top, src.Width, 1, GraphicsUnit.Pixel);
        if (dst.Bottom < full.Bottom)
            graphics.DrawImage(source, new Rectangle(dst.Left, dst.Bottom, dst.Width, full.Bottom - dst.Bottom),
                src.Left, src.Bottom - 1, src.Width, 1, GraphicsUnit.Pixel);

        // 四角（单像素重复，等价于采样器对两个轴同时 clamp）。
        FillCorner(graphics, source, src.Left, src.Top, full.Left, full.Top, dst.Left - full.Left, dst.Top - full.Top);
        FillCorner(graphics, source, src.Right - 1, src.Top, dst.Right, full.Top, full.Right - dst.Right, dst.Top - full.Top);
        FillCorner(graphics, source, src.Left, src.Bottom - 1, full.Left, dst.Bottom, dst.Left - full.Left, full.Bottom - dst.Bottom);
        FillCorner(graphics, source, src.Right - 1, src.Bottom - 1, dst.Right, dst.Bottom, full.Right - dst.Right, full.Bottom - dst.Bottom);
    }

    private static void FillCorner(
        Graphics graphics, Image source, int sourceX, int sourceY, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        graphics.DrawImage(source, new Rectangle(x, y, width, height),
            sourceX, sourceY, 1, 1, GraphicsUnit.Pixel);
    }

    private static Brush? FillBrush(RectangleF bounds, SurfaceDrawParams p)
    {
        var stops = p.Gradient;
        if (stops is { Count: >= 2 })
        {
            var ordered = new List<SurfaceGradientStop>(stops);
            ordered.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));

            var brush = new LinearGradientBrush(
                bounds, Color.Transparent, Color.Transparent, p.AngleDeg ?? 90f);
            var blend = new ColorBlend(ordered.Count);
            var colors = new Color[ordered.Count];
            var positions = new float[ordered.Count];
            for (var i = 0; i < ordered.Count; i++)
            {
                colors[i] = Color.FromArgb(ordered[i].Argb);
                positions[i] = Clamp01(ordered[i].Offset);
            }

            if (positions[0] > 0f) positions[0] = 0f;
            if (positions[^1] < 1f) positions[^1] = 1f;
            blend.Colors = colors;
            blend.Positions = positions;
            brush.InterpolationColors = blend;
            return brush;
        }

        return p.ColorArgb is { } argb ? new SolidBrush(Color.FromArgb(argb)) : null;
    }

    private static bool TryColor(in SurfaceDrawParams p, float opacity, out Color color)
    {
        color = Color.Empty;
        if (p.ColorArgb is not { } argb) return false;

        var source = Color.FromArgb(argb);
        var alpha = (int)Math.Round(source.A * Clamp01(opacity));
        color = Color.FromArgb(alpha, source.R, source.G, source.B);
        return true;
    }

    private static bool PaintSpot(
        GdiFrameTarget target, SurfaceDrawStep step, RectangleF bounds, float radius)
    {
        if (!TryColor(step.Params, step.Opacity, out var color)) return false;

        var diameter = Math.Max(1f, Math.Min(bounds.Width, bounds.Height) * (step.Params.RadiusDip ?? 0.55f) * 2f);
        // 光斑中心按受光角偏移（不再恒在几何中心）：同一材质在两个光态下得到不同分布。
        var radians = (step.Params.AngleDeg ?? 0f) * Math.PI / 180d;
        var offset = Math.Min(bounds.Width, bounds.Height) * 0.25f;
        var centerX = bounds.X + bounds.Width / 2f + (float)Math.Cos(radians) * offset;
        var centerY = bounds.Y + bounds.Height / 2f - (float)Math.Sin(radians) * offset;
        var path = new GraphicsPath();
        try
        {
            path.AddEllipse(centerX - diameter / 2f, centerY - diameter / 2f, diameter, diameter);
            if (path.PointCount <= 0) return false;

            var surround = new Color[path.PointCount];
            for (var i = 0; i < surround.Length; i++) surround[i] = Color.Transparent;
            using var brush = new PathGradientBrush(path)
            {
                CenterColor = color,
                SurroundColors = surround,
                FocusScales = new PointF(0.5f, 0.5f),
            };
            target.Graphics.FillPath(brush, path);
            return true;
        }
        finally
        {
            path.Dispose();
        }
    }

    private static GraphicsPath RoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0f || bounds.Width <= 0f || bounds.Height <= 0f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var diameter = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180f, 90f);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270f, 90f);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0f, 90f);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    private static RectangleF Deflate(RectangleF bounds, float amount)
        => new(bounds.X + amount, bounds.Y + amount,
            Math.Max(0f, bounds.Width - amount * 2f), Math.Max(0f, bounds.Height - amount * 2f));

    private static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;
}
