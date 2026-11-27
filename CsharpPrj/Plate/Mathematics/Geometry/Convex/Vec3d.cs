namespace MathematicalAlgorithms.Geometry;

/// <summary>双精度二维向量（cm 平面坐标，用于凸多边形挤出）。</summary>
public readonly record struct Vec2d(double X, double Y)
{
    public static Vec2d operator +(in Vec2d a, in Vec2d b) => new(a.X + b.X, a.Y + b.Y);

    public static Vec2d operator -(in Vec2d a, in Vec2d b) => new(a.X - b.X, a.Y - b.Y);

    public static Vec2d operator *(in Vec2d a, double s) => new(a.X * s, a.Y * s);

    public double Cross(in Vec2d o) => X * o.Y - Y * o.X;
}

/// <summary>双精度三维向量（单位 cm；几何层唯一长度口径）。</summary>
public readonly record struct Vec3d(double X, double Y, double Z)
{
    public static readonly Vec3d Zero = new(0, 0, 0);
    public static readonly Vec3d One = new(1, 1, 1);

    public static Vec3d operator +(in Vec3d a, in Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3d operator -(in Vec3d a, in Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3d operator -(in Vec3d a) => new(-a.X, -a.Y, -a.Z);

    public static Vec3d operator *(in Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public static Vec3d operator *(double s, in Vec3d a) => new(a.X * s, a.Y * s, a.Z * s);

    public static Vec3d operator /(in Vec3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    public double LengthSquared => X * X + Y * Y + Z * Z;

    public double Length => Math.Sqrt(LengthSquared);

    public double Dot(in Vec3d o) => X * o.X + Y * o.Y + Z * o.Z;

    public Vec3d Cross(in Vec3d o) =>
        new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);

    public Vec3d Abs() => new(Math.Abs(X), Math.Abs(Y), Math.Abs(Z));

    /// <summary>单位化；零长度返回 <see cref="Zero"/>（调用方须显式判零，不静默兜底方向）。</summary>
    public Vec3d Normalized()
    {
        double length = Length;
        return length > 0 ? this / length : Zero;
    }

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public static Vec3d Min(in Vec3d a, in Vec3d b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));

    public static Vec3d Max(in Vec3d a, in Vec3d b) =>
        new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

    public static double Dot(in Vec3d a, in Vec3d b) => a.Dot(b);
}

/// <summary>整数三维坐标（格/阵列步数；与 <see cref="Vec3d"/> 的 cm 口径分离）。</summary>
public readonly record struct Vec3i(int X, int Y, int Z)
{
    public static readonly Vec3i Zero = new(0, 0, 0);
}
