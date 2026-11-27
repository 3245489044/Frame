namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 凸基元工厂：砖/石板（Box）、梁/柱/扶壁（Prism）、柱（Cylinder）、拱石/斜撑（Wedge）。
/// <para>所有基元都只是「半空间列表」的便捷构造，不新增几何表示。</para>
/// </summary>
public static class ConvexPrimitives
{
    /// <summary>中心在原点、半尺寸为 <paramref name="halfExtents"/> 的盒。</summary>
    public static Convex Box(in Vec3d halfExtents)
    {
        var h = halfExtents.Abs();
        Span<Plane> planes = stackalloc Plane[6];
        new Aabbd(-h, h).ToPlanes(planes);
        return new Convex(planes);
    }

    public static Convex Box(in Vec3d min, in Vec3d max)
    {
        Span<Plane> planes = stackalloc Plane[6];
        new Aabbd(min, max).ToPlanes(planes);
        return new Convex(planes);
    }

    public static Convex Cube(double halfSize) => Box(new Vec3d(halfSize, halfSize, halfSize));

    /// <summary>
    /// 凸多边形沿 Y 轴挤出：<paramref name="polygon"/> 为 XZ 平面上的凸多边形（顺时针/逆时针均可，
    /// 内部按质心侧自动定向）。
    /// </summary>
    public static Convex Prism(ReadOnlySpan<Vec2d> polygon, double bottomY, double height)
    {
        if (polygon.Length < 3)
            throw new ArgumentException($"棱柱截面至少 3 个顶点，实际 {polygon.Length}", nameof(polygon));
        if (!(height > 0)) throw new ArgumentOutOfRangeException(nameof(height), height, "棱柱高度必须为正");

        var center = Vec2dCenter(polygon);
        var planes = new Plane[polygon.Length + 2];

        for (int i = 0; i < polygon.Length; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Length];
            double dx = b.X - a.X;
            double dz = b.Y - a.Y;
            var normal = new Vec3d(dz, 0, -dx);
            if (normal.LengthSquared <= 1e-18)
                throw new ArgumentException($"截面第 {i} 条边长度为零", nameof(polygon));

            normal = normal.Normalized();
            double midX = (a.X + b.X) * 0.5;
            double midZ = (a.Y + b.Y) * 0.5;
            if (normal.X * (center.X - midX) + normal.Z * (center.Y - midZ) > 0) normal = -normal;

            planes[i] = new Plane(normal, normal.X * a.X + normal.Z * a.Y);
        }

        planes[^2] = new Plane(new Vec3d(0, -1, 0), -bottomY);
        planes[^1] = new Plane(new Vec3d(0, 1, 0), bottomY + height);
        return new Convex(planes);
    }

    /// <summary>正 n 棱柱（n ≥ 6 近似圆柱）：外接圆半径 <paramref name="radius"/>。</summary>
    public static Convex Cylinder(double radius, double bottomY, double height, int sides = 8)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius), radius, "半径必须为正");
        if (sides < 3) throw new ArgumentOutOfRangeException(nameof(sides), sides, "棱数至少 3");

        var polygon = new Vec2d[sides];
        for (int i = 0; i < sides; i++)
        {
            double angle = 2 * Math.PI * i / sides;
            polygon[i] = new Vec2d(radius * Math.Cos(angle), radius * Math.Sin(angle));
        }

        return Prism(polygon, bottomY, height);
    }

    /// <summary>
    /// 楔形（5 平面）：沿 Z 轴挤出、截面为直角三角形（直角边 a、h），底面位于 y=0。
    /// </summary>
    public static Convex Wedge(double a, double height, double depth)
    {
        if (!(a > 0)) throw new ArgumentOutOfRangeException(nameof(a), a, "楔形宽必须为正");
        if (!(height > 0)) throw new ArgumentOutOfRangeException(nameof(height), height, "楔形高必须为正");
        if (!(depth > 0)) throw new ArgumentOutOfRangeException(nameof(depth), depth, "楔形深必须为正");

        var diagonal = new Vec3d(height, a, 0).Normalized();
        double offset = diagonal.X * a;

        return new Convex(new[]
        {
            new Plane(new Vec3d(-1, 0, 0), 0),
            new Plane(new Vec3d(0, -1, 0), 0),
            new Plane(new Vec3d(0, 0, -1), 0),
            new Plane(new Vec3d(0, 0, 1), depth),
            new Plane(diagonal, offset),
        });
    }

    private static Vec2d Vec2dCenter(ReadOnlySpan<Vec2d> polygon)
    {
        var sum = new Vec2d(0, 0);
        for (int i = 0; i < polygon.Length; i++) sum += polygon[i];
        return new Vec2d(sum.X / polygon.Length, sum.Y / polygon.Length);
    }
}
