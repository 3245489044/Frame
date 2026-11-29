namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 3×3 对称二阶张量（应力/应变）。按对称性只存 6 个独立分量：
/// <c>xx, yy, zz, xy, xz, yz</c>，且 <c>M[row,col] = M[col,row]</c>。
/// <para>内部 double；输出到渲染/ABI 时才收敛 float。</para>
/// </summary>
public readonly struct Tensor3 : IEquatable<Tensor3>
{
    /// <summary>(0,0) 分量。</summary>
    public readonly double XX;

    /// <summary>(1,1) 分量。</summary>
    public readonly double YY;

    /// <summary>(2,2) 分量。</summary>
    public readonly double ZZ;

    /// <summary>(0,1) = (1,0) 分量。</summary>
    public readonly double XY;

    /// <summary>(0,2) = (2,0) 分量。</summary>
    public readonly double XZ;

    /// <summary>(1,2) = (2,1) 分量。</summary>
    public readonly double YZ;

    /// <param name="xx">(0,0)。</param>
    /// <param name="yy">(1,1)。</param>
    /// <param name="zz">(2,2)。</param>
    /// <param name="xy">(0,1) = (1,0)。</param>
    /// <param name="xz">(0,2) = (2,0)。</param>
    /// <param name="yz">(1,2) = (2,1)。</param>
    public Tensor3(double xx, double yy, double zz, double xy, double xz, double yz)
    {
        XX = xx;
        YY = yy;
        ZZ = zz;
        XY = xy;
        XZ = xz;
        YZ = yz;
    }

    /// <summary>零张量。</summary>
    public static Tensor3 Zero => default;

    /// <summary>单位张量。</summary>
    public static Tensor3 Identity => new(1.0, 1.0, 1.0, 0.0, 0.0, 0.0);

    /// <summary>迹 <c>tr(T) = T.XX + T.YY + T.ZZ</c>。</summary>
    public double Trace => XX + YY + ZZ;

    /// <summary>对称矩阵行列式。</summary>
    public double Determinant
        => XX * (YY * ZZ - YZ * YZ)
           - XY * (XY * ZZ - YZ * XZ)
           + XZ * (XY * YZ - YY * XZ);

    /// <summary>按行列读取（对称，行列可交换）；行列必须在 [0,2]。</summary>
    public double this[int row, int column]
    {
        get
        {
            if ((uint)row > 2u)
                throw new ArgumentOutOfRangeException(nameof(row), row, "行必须在 [0,2] 内");
            if ((uint)column > 2u)
                throw new ArgumentOutOfRangeException(nameof(column), column, "列必须在 [0,2] 内");

            int r = Math.Min(row, column);
            int c = Math.Max(row, column);
            return (r, c) switch
            {
                (0, 0) => XX,
                (0, 1) => XY,
                (0, 2) => XZ,
                (1, 1) => YY,
                (1, 2) => YZ,
                _ => ZZ,
            };
        }
    }

    /// <summary>双点积 <c>A : B = Σ_ij A_ij B_ij</c>（对称张量展开为 6 项 + 2×非对角）。</summary>
    public double DoubleContract(in Tensor3 other)
        => XX * other.XX + YY * other.YY + ZZ * other.ZZ
           + 2.0 * (XY * other.XY + XZ * other.XZ + YZ * other.YZ);

    public static Tensor3 operator +(in Tensor3 a, in Tensor3 b)
        => new(a.XX + b.XX, a.YY + b.YY, a.ZZ + b.ZZ, a.XY + b.XY, a.XZ + b.XZ, a.YZ + b.YZ);

    public static Tensor3 operator -(in Tensor3 a, in Tensor3 b)
        => new(a.XX - b.XX, a.YY - b.YY, a.ZZ - b.ZZ, a.XY - b.XY, a.XZ - b.XZ, a.YZ - b.YZ);

    public static Tensor3 operator *(in Tensor3 a, double scale)
        => new(a.XX * scale, a.YY * scale, a.ZZ * scale, a.XY * scale, a.XZ * scale, a.YZ * scale);

    public static Tensor3 operator *(double scale, in Tensor3 a) => a * scale;

    public bool Equals(Tensor3 other)
        => XX == other.XX && YY == other.YY && ZZ == other.ZZ
           && XY == other.XY && XZ == other.XZ && YZ == other.YZ;

    public override bool Equals(object? obj) => obj is Tensor3 other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(XX, YY, ZZ, XY, XZ, YZ);

    public static bool operator ==(in Tensor3 left, in Tensor3 right) => left.Equals(right);

    public static bool operator !=(in Tensor3 left, in Tensor3 right) => !left.Equals(right);

    public override string ToString()
        => $"Tensor3[xx={XX}, yy={YY}, zz={ZZ}, xy={XY}, xz={XZ}, yz={YZ}]";
}
