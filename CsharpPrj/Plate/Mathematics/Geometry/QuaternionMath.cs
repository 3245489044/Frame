namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 双精度单位四元数（x, y, z, w），与 TS 侧 <c>fragmentRest.Quat</c> 同序同式。
/// <para>只做姿态派生所需的三件事：轴角构造、乘法组合、向量旋转；不做归一化（轴必须由调用方归一）。</para>
/// <para><see cref="Rotate"/> 与碎片着色器 <c>qrot</c> 同一公式，保证 CPU 姿态与 GPU 渲染逐值一致。</para>
/// </summary>
public readonly record struct Quat(double X, double Y, double Z, double W)
{
    public static Quat Identity => new(0, 0, 0, 1);

    /// <summary>绕轴 (ax, ay, az) 旋转 <paramref name="angle"/> 弧度；轴必须已归一化。</summary>
    public static Quat FromAxisAngle(double ax, double ay, double az, double angle)
    {
        double half = angle * 0.5;
        double sin = Math.Sin(half);
        return new Quat(ax * sin, ay * sin, az * sin, Math.Cos(half));
    }

    /// <summary>组合 <paramref name="a"/> ∘ <paramref name="b"/>（先 b 后 a）。</summary>
    public static Quat Multiply(in Quat a, in Quat b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    /// <summary>旋转向量 (x, y, z)。</summary>
    public (double X, double Y, double Z) Rotate(double x, double y, double z)
    {
        double tx = 2 * (Y * z - Z * y);
        double ty = 2 * (Z * x - X * z);
        double tz = 2 * (X * y - Y * x);
        return (
            x + W * tx + (Y * tz - Z * ty),
            y + W * ty + (Z * tx - X * tz),
            z + W * tz + (X * ty - Y * tx));
    }

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
}
