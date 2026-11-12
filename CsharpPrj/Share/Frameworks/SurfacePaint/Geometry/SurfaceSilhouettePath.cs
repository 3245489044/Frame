#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using UiBackend;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 轮廓 → <see cref="GraphicsPath"/> 的**唯一 GDI 转换点**：逐条回放 <see cref="SurfacePath"/>，
/// 命令次序与 <c>SurfaceGeometry.Path</c> 相同，保证矩形迁移后顶点级一致。
/// </summary>
public static class SurfaceSilhouettePath
{
    /// <summary>轮廓 → GDI 路径（调用方负责释放）。</summary>
    /// <param name="silhouette">轮廓。</param>
    public static GraphicsPath ToGraphicsPath(SurfaceSilhouette silhouette)
    {
        ArgumentNullException.ThrowIfNull(silhouette);
        return FromPath(silhouette.ToPath());
    }

    /// <summary>载体无关路径 → GDI 路径（调用方负责释放）。</summary>
    /// <param name="path">路径命令序列。</param>
    public static GraphicsPath FromPath(SurfacePath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var result = new GraphicsPath();
        var started = false;
        double currentX = 0;
        double currentY = 0;

        foreach (var segment in path.Segments)
        {
            switch (segment)
            {
                case SurfaceMove move:
                    currentX = move.X;
                    currentY = move.Y;
                    break;

                case SurfaceLine line:
                    if (!started)
                    {
                        result.StartFigure();
                        started = true;
                    }

                    result.AddLine((float)currentX, (float)currentY, (float)line.X, (float)line.Y);
                    currentX = line.X;
                    currentY = line.Y;
                    break;

                case SurfaceArc arc:
                    if (!started)
                    {
                        result.StartFigure();
                        started = true;
                    }

                    result.AddArc(
                        (float)(arc.CenterX - arc.Radius),
                        (float)(arc.CenterY - arc.Radius),
                        (float)(arc.Radius * 2),
                        (float)(arc.Radius * 2),
                        (float)arc.StartDegrees,
                        (float)arc.SweepDegrees);

                    var endRadians = (arc.StartDegrees + arc.SweepDegrees) * Math.PI / 180.0;
                    currentX = arc.CenterX + arc.Radius * Math.Cos(endRadians);
                    currentY = arc.CenterY + arc.Radius * Math.Sin(endRadians);
                    break;

                case SurfaceQuad quad:
                    if (!started)
                    {
                        result.StartFigure();
                        started = true;
                    }

                    AddQuadraticBezier(result, currentX, currentY, quad.ControlX, quad.ControlY, quad.X, quad.Y);
                    currentX = quad.X;
                    currentY = quad.Y;
                    break;

                case SurfaceCubic cubic:
                    if (!started)
                    {
                        result.StartFigure();
                        started = true;
                    }

                    result.AddBezier(
                        (float)currentX, (float)currentY,
                        (float)cubic.C1X, (float)cubic.C1Y,
                        (float)cubic.C2X, (float)cubic.C2Y,
                        (float)cubic.X, (float)cubic.Y);
                    currentX = cubic.X;
                    currentY = cubic.Y;
                    break;

                case SurfaceClose _:
                    result.CloseFigure();
                    started = false;
                    break;
            }
        }

        return result;
    }

    /// <summary>
    /// 矩形等价判据（机械复算）：顶点级逐点比较 + 1-bit 填充逐像素 XOR。
    /// </summary>
    /// <param name="rect">目标矩形（设备像素，允许小数）。</param>
    /// <param name="radii">四角半径（设备像素）。</param>
    /// <param name="report">可打印证据串。</param>
    public static bool VerifyRectEquivalence(RectangleF rect, CornerRadii radii, out string report)
    {
        using var baseline = SurfaceGeometry.Path(rect, radii);
        using var candidate = ToGraphicsPath(new RectSilhouette(rect.X, rect.Y, rect.Width, rect.Height, radii));

        var baselinePoints = baseline.PathPoints;
        var candidatePoints = candidate.PathPoints;
        var baselineTypes = baseline.PathTypes;
        var candidateTypes = candidate.PathTypes;

        var countMismatch = baselinePoints.Length != candidatePoints.Length ? 1 : 0;
        var typeMismatch = 0;
        var maxDelta = 0.0;

        var shared = Math.Min(baselinePoints.Length, candidatePoints.Length);
        for (var i = 0; i < shared; i++)
        {
            maxDelta = Math.Max(maxDelta, Math.Abs(baselinePoints[i].X - candidatePoints[i].X));
            maxDelta = Math.Max(maxDelta, Math.Abs(baselinePoints[i].Y - candidatePoints[i].Y));
        }

        var sharedTypes = Math.Min(baselineTypes.Length, candidateTypes.Length);
        for (var i = 0; i < sharedTypes; i++)
        {
            if (baselineTypes[i] != candidateTypes[i]) typeMismatch++;
        }

        var pixelXor = PixelXor(baseline, candidate, rect);

        report =
            $"rect=({rect.X},{rect.Y},{rect.Width},{rect.Height}) radii=({radii.TopLeft},{radii.TopRight},{radii.BottomRight},{radii.BottomLeft}) " +
            $"legacyPoints={baselinePoints.Length} candidatePoints={candidatePoints.Length} " +
            $"countMismatch={countMismatch} typeMismatch={typeMismatch} maxVertexDelta={maxDelta:R} pixelXor={pixelXor}";

        // 顶点容差只吸收 GDI 内部采样噪声；同一 float 算式下 maxDelta 应恰为 0。
        return countMismatch == 0 && typeMismatch == 0 && maxDelta <= 1e-6 && pixelXor == 0;
    }

    /// <summary>
    /// 矩形等价矩阵（直角 / 同半径 / 不等半径 / 超限 × 整数盒 / 小数盒）。
    /// </summary>
    /// <param name="report">逐例证据串（换行分隔）。</param>
    public static bool VerifyRectMatrix(out string report)
    {
        var cases = new (RectangleF Rect, CornerRadii Radii)[]
        {
            (new RectangleF(0, 0, 100, 60), CornerRadii.Zero),
            (new RectangleF(0, 0, 100, 60), CornerRadii.Uniform(10)),
            (new RectangleF(0.5f, 0.25f, 100.5f, 60.75f), CornerRadii.Uniform(7.3f)),
            (new RectangleF(0, 0, 40, 40), new CornerRadii(2, 8, 16, 4)),
            (new RectangleF(0, 0, 20, 10), CornerRadii.Uniform(50)),
            (new RectangleF(-3.5f, 2.25f, 33.3f, 17.7f), CornerRadii.Uniform(4.25f)),
            (new RectangleF(0, 0, 1, 1), CornerRadii.Uniform(0.5f)),
            (new RectangleF(0, 0, 100, 60), new CornerRadii(0, 10, 0, 10)),
        };

        var lines = new string[cases.Length];
        var passed = true;
        for (var i = 0; i < cases.Length; i++)
        {
            var ok = VerifyRectEquivalence(cases[i].Rect, cases[i].Radii, out var line);
            lines[i] = $"[{(ok ? "PASS" : "FAIL")}] {line}";
            passed &= ok;
        }

        report = string.Join(Environment.NewLine, lines);
        return passed;
    }

    private static int PixelXor(GraphicsPath baseline, GraphicsPath candidate, RectangleF rect)
    {
        var left = (int)Math.Floor(Math.Min(rect.Left, rect.Right)) - 2;
        var top = (int)Math.Floor(Math.Min(rect.Top, rect.Bottom)) - 2;
        var right = (int)Math.Ceiling(Math.Max(rect.Left, rect.Right)) + 2;
        var bottom = (int)Math.Ceiling(Math.Max(rect.Top, rect.Bottom)) + 2;
        var width = Math.Max(1, right - left);
        var height = Math.Max(1, bottom - top);

        using var first = new Bitmap(width, height);
        using var second = new Bitmap(width, height);
        Fill(first, baseline, left, top);
        Fill(second, candidate, left, top);

        var xor = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (first.GetPixel(x, y) != second.GetPixel(x, y)) xor++;
            }
        }

        return xor;
    }

    private static void Fill(Bitmap bitmap, GraphicsPath path, int offsetX, int offsetY)
    {
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.Clear(Color.Transparent);
        graphics.TranslateTransform(-offsetX, -offsetY);
        using var brush = new SolidBrush(Color.White);
        graphics.FillPath(brush, path);
    }

    private static void AddQuadraticBezier(
        GraphicsPath path, double x0, double y0, double cx, double cy, double x1, double y1)
    {
        // 二次 → 三次的精确等价：C1 = P0 + 2/3(C−P0)，C2 = P1 + 2/3(C−P1)。
        var c1x = x0 + 2.0 / 3.0 * (cx - x0);
        var c1y = y0 + 2.0 / 3.0 * (cy - y0);
        var c2x = x1 + 2.0 / 3.0 * (cx - x1);
        var c2y = y1 + 2.0 / 3.0 * (cy - y1);
        path.AddBezier(
            (float)x0, (float)y0, (float)c1x, (float)c1y, (float)c2x, (float)c2y, (float)x1, (float)y1);
    }
}
