namespace Physics2D;

/// <summary>
/// 二维向量（世界坐标，像素，Y 向下）。
/// 与契约一致：公开可变字段，便于消费方直接读写位置/速度。
/// </summary>
public struct Vec2
{
    public double X;
    public double Y;

    public Vec2(double x, double y)
    {
        X = x;
        Y = y;
    }

    public static Vec2 Zero => new(0d, 0d);

    public double LengthSquared => (X * X) + (Y * Y);

    public double Length => Math.Sqrt(LengthSquared);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);

    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);

    public static Vec2 operator *(Vec2 a, double scale) => new(a.X * scale, a.Y * scale);

    public static Vec2 operator *(double scale, Vec2 a) => new(a.X * scale, a.Y * scale);

    public override string ToString() => $"({X:0.###}, {Y:0.###})";
}
