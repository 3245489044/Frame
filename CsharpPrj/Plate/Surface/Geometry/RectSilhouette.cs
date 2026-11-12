#nullable enable

using System;

namespace UiBackend;

/// <summary>
/// 矩形 + 四角半径轮廓（**迁移基线**）：与今天的 <c>SurfaceGeometry.Path</c> 同一夹取与同一路径序列，
/// 因此改成轮廓绘制后 CPU 侧逐顶点/逐像素不变。
/// </summary>
public sealed class RectSilhouette : SurfaceSilhouette
{
    private const double HalfPi = Math.PI / 2.0;

    /// <summary>按盒 + 四角半径构造（半径按 <see cref="BorderGeometry.Clamp"/> 夹取）。</summary>
    /// <param name="x">左上 X。</param>
    /// <param name="y">左上 Y。</param>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    /// <param name="radii">四角半径（与几何同单位）。</param>
    public RectSilhouette(double x, double y, double width, double height, CornerRadii radii)
    {
        X = x;
        Y = y;
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
        Radii = BorderGeometry.Clamp(radii, Width, Height);
    }

    /// <summary>左上 X。</summary>
    public double X { get; }

    /// <summary>左上 Y。</summary>
    public double Y { get; }

    /// <summary>宽（≥0）。</summary>
    public double Width { get; }

    /// <summary>高（≥0）。</summary>
    public double Height { get; }

    /// <summary>已夹取的四角半径。</summary>
    public CornerRadii Radii { get; }

    /// <summary>是否退化（宽或高为 0）。</summary>
    public bool IsDegenerate => Width <= 0 || Height <= 0;

    /// <inheritdoc />
    public override SurfaceBox Bounds => new(X, Y, Width, Height);

    /// <inheritdoc />
    public override bool IsRect => true;

    /// <inheritdoc />
    public override bool Contains(double x, double y)
    {
        if (IsDegenerate) return false;
        if (x < X || x > X + Width || y < Y || y > Y + Height) return false;

        var tl = Radii.TopLeft;
        var tr = Radii.TopRight;
        var br = Radii.BottomRight;
        var bl = Radii.BottomLeft;

        if (tl > 0 && x < X + tl && y < Y + tl) return DistanceSquared(x, y, X + tl, Y + tl) <= tl * tl;
        if (tr > 0 && x > X + Width - tr && y < Y + tr) return DistanceSquared(x, y, X + Width - tr, Y + tr) <= tr * tr;
        if (br > 0 && x > X + Width - br && y > Y + Height - br) return DistanceSquared(x, y, X + Width - br, Y + Height - br) <= br * br;
        if (bl > 0 && x < X + bl && y > Y + Height - bl) return DistanceSquared(x, y, X + bl, Y + Height - bl) <= bl * bl;

        return true;
    }

    /// <inheritdoc />
    public override double SignedDistance(double x, double y)
    {
        if (IsDegenerate) return -Math.Max(0, Math.Min(Math.Abs(x - X), Math.Abs(y - Y)));
        var distance = DistanceToBoundary(x, y);
        return Contains(x, y) ? distance : -distance;
    }

    /// <inheritdoc />
    public override (double X, double Y) PointAt(double t)
    {
        var total = PerimeterLength;
        if (total <= 0) return (X, Y);

        var local = t - Math.Floor(t);
        var target = local * total;

        var top = Math.Max(0, Width - Radii.TopLeft - Radii.TopRight);
        var right = Math.Max(0, Height - Radii.TopRight - Radii.BottomRight);
        var bottom = Math.Max(0, Width - Radii.BottomLeft - Radii.BottomRight);
        var left = Math.Max(0, Height - Radii.TopLeft - Radii.BottomLeft);
        var arcLength = Radii.TopRight * HalfPi;
        var arcBr = Radii.BottomRight * HalfPi;
        var arcBl = Radii.BottomLeft * HalfPi;
        var arcTl = Radii.TopLeft * HalfPi;

        if (Consume(top, ref target)) return (X + Radii.TopLeft + target, Y);
        target -= top;

        if (Consume(arcLength, ref target)) return ArcPoint(X + Width - Radii.TopRight, Y + Radii.TopRight, Radii.TopRight, 270, 90, target / Math.Max(arcLength, 1e-12));
        target -= arcLength;

        if (Consume(right, ref target)) return (X + Width, Y + Radii.TopRight + target);
        target -= right;

        if (Consume(arcBr, ref target)) return ArcPoint(X + Width - Radii.BottomRight, Y + Height - Radii.BottomRight, Radii.BottomRight, 0, 90, target / Math.Max(arcBr, 1e-12));
        target -= arcBr;

        if (Consume(bottom, ref target)) return (X + Width - Radii.BottomRight - target, Y + Height);
        target -= bottom;

        if (Consume(arcBl, ref target)) return ArcPoint(X + Radii.BottomLeft, Y + Height - Radii.BottomLeft, Radii.BottomLeft, 90, 90, target / Math.Max(arcBl, 1e-12));
        target -= arcBl;

        if (Consume(left, ref target)) return (X, Y + Height - Radii.BottomLeft - target);
        target -= left;

        if (Consume(arcTl, ref target)) return ArcPoint(X + Radii.TopLeft, Y + Radii.TopLeft, Radii.TopLeft, 180, 90, target / Math.Max(arcTl, 1e-12));

        return (X + Radii.TopLeft, Y);
    }

    /// <inheritdoc />
    public override (double X, double Y) Normal(double t)
    {
        var point = PointAt(t);
        var step = 0.01;
        var gx = SignedDistance(point.X + step, point.Y) - SignedDistance(point.X - step, point.Y);
        var gy = SignedDistance(point.X, point.Y + step) - SignedDistance(point.X, point.Y - step);
        var length = Math.Sqrt(gx * gx + gy * gy);
        if (length < 1e-12) return (0, -1);
        return (-gx / length, -gy / length);
    }

    /// <inheritdoc />
    public override SurfaceSilhouette Inset(double d)
    {
        if (d <= 0) return this;
        var radii = new CornerRadii(
            Math.Max(0f, Radii.TopLeft - (float)d),
            Math.Max(0f, Radii.TopRight - (float)d),
            Math.Max(0f, Radii.BottomRight - (float)d),
            Math.Max(0f, Radii.BottomLeft - (float)d));
        return new RectSilhouette(X + d, Y + d, Width - 2 * d, Height - 2 * d, radii);
    }

    /// <inheritdoc />
    public override SurfacePath ToPath() => SurfacePath.FromRoundedRect(X, Y, Width, Height, Radii);

    /// <inheritdoc />
    public override double PerimeterLength
    {
        get
        {
            if (IsDegenerate) return 0;
            var straight =
                Math.Max(0, Width - Radii.TopLeft - Radii.TopRight) +
                Math.Max(0, Height - Radii.TopRight - Radii.BottomRight) +
                Math.Max(0, Width - Radii.BottomLeft - Radii.BottomRight) +
                Math.Max(0, Height - Radii.TopLeft - Radii.BottomLeft);
            var arcs = (Radii.TopLeft + Radii.TopRight + Radii.BottomRight + Radii.BottomLeft) * HalfPi;
            return straight + arcs;
        }
    }

    /// <inheritdoc />
    public override double Area
    {
        get
        {
            if (IsDegenerate) return 0;
            var cut = (1 - Math.PI / 4) *
                      (Radii.TopLeft * Radii.TopLeft + Radii.TopRight * Radii.TopRight +
                       Radii.BottomRight * Radii.BottomRight + Radii.BottomLeft * Radii.BottomLeft);
            return Math.Max(0, Width * Height - cut);
        }
    }

    private static bool Consume(double length, ref double remaining)
        => length > 1e-12 && remaining < length;

    private static (double X, double Y) ArcPoint(
        double cx, double cy, double radius, double startDegrees, double sweepDegrees, double fraction)
    {
        var degrees = startDegrees + sweepDegrees * Math.Clamp(fraction, 0, 1);
        var radians = degrees * Math.PI / 180.0;
        return (cx + radius * Math.Cos(radians), cy + radius * Math.Sin(radians));
    }

    private double DistanceToBoundary(double x, double y)
    {
        var best = double.MaxValue;

        best = Math.Min(best, SegmentDistance(x, y, X + Radii.TopLeft, Y, X + Width - Radii.TopRight, Y));
        best = Math.Min(best, SegmentDistance(x, y, X + Width, Y + Radii.TopRight, X + Width, Y + Height - Radii.BottomRight));
        best = Math.Min(best, SegmentDistance(x, y, X + Width - Radii.BottomRight, Y + Height, X + Radii.BottomLeft, Y + Height));
        best = Math.Min(best, SegmentDistance(x, y, X, Y + Height - Radii.BottomLeft, X, Y + Radii.TopLeft));

        if (Radii.TopRight > 0) best = Math.Min(best, ArcDistance(x, y, X + Width - Radii.TopRight, Y + Radii.TopRight, Radii.TopRight, 270, 90));
        if (Radii.BottomRight > 0) best = Math.Min(best, ArcDistance(x, y, X + Width - Radii.BottomRight, Y + Height - Radii.BottomRight, Radii.BottomRight, 0, 90));
        if (Radii.BottomLeft > 0) best = Math.Min(best, ArcDistance(x, y, X + Radii.BottomLeft, Y + Height - Radii.BottomLeft, Radii.BottomLeft, 90, 90));
        if (Radii.TopLeft > 0) best = Math.Min(best, ArcDistance(x, y, X + Radii.TopLeft, Y + Radii.TopLeft, Radii.TopLeft, 180, 90));

        return best;
    }

    private static double ArcDistance(
        double x, double y, double cx, double cy, double radius, double startDegrees, double sweepDegrees)
    {
        var angle = Math.Atan2(y - cy, x - cx) * 180.0 / Math.PI;
        if (angle < 0) angle += 360;

        var start = Normalize(startDegrees);
        var end = Normalize(startDegrees + sweepDegrees);
        var inside = start <= end
            ? angle >= start && angle <= end
            : angle >= start || angle <= end;

        if (!inside) return double.MaxValue;
        return Math.Abs(Math.Sqrt(DistanceSquared(x, y, cx, cy)) - radius);
    }

    private static double Normalize(double degrees)
    {
        var value = degrees % 360.0;
        return value < 0 ? value + 360 : value;
    }

    private static double SegmentDistance(
        double px, double py, double ax, double ay, double bx, double by)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared < 1e-12) return Math.Sqrt(DistanceSquared(px, py, ax, ay));

        var t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lengthSquared, 0, 1);
        return Math.Sqrt(DistanceSquared(px, py, ax + t * dx, ay + t * dy));
    }

    private static double DistanceSquared(double ax, double ay, double bx, double by)
    {
        var dx = ax - bx;
        var dy = ay - by;
        return dx * dx + dy * dy;
    }
}
