using MathematicalAlgorithms.Geometry;

namespace MathematicalAlgorithms.Fields;

/// <summary>
/// 格心三分量矢量场：静态 <see cref="Trilinear"/> 供世界层直接对三个 Span 采样；
/// 实例视图（网格 + 三个数组）供非热路径复用。
/// </summary>
public readonly struct VectorField3
{
    private readonly double[]? _x;
    private readonly double[]? _y;
    private readonly double[]? _z;

    public VectorField3(in Grid3 grid, double[] x, double[] y, double[] z)
    {
        Validate(x, in grid, nameof(x));
        Validate(y, in grid, nameof(y));
        Validate(z, in grid, nameof(z));
        Grid = grid;
        _x = x;
        _y = y;
        _z = z;
    }

    /// <summary>网格定义（<see langword="default"/> 时为零格）。</summary>
    public Grid3 Grid { get; }

    /// <summary>是否未初始化（<see langword="default"/> 构造）。</summary>
    public bool IsEmpty => _x is null;

    /// <summary>X 分量逐点数组。</summary>
    public ReadOnlySpan<double> X => _x;

    /// <summary>Y 分量逐点数组。</summary>
    public ReadOnlySpan<double> Y => _y;

    /// <summary>Z 分量逐点数组。</summary>
    public ReadOnlySpan<double> Z => _z;

    /// <summary>
    /// 对三个分量逐分量三线性采样；越界取 0（速度场在域外视为静止）。
    /// </summary>
    public static void Trilinear(
        ReadOnlySpan<double> xValues, ReadOnlySpan<double> yValues, ReadOnlySpan<double> zValues,
        in Grid3 grid, double x, double y, double z,
        out double vx, out double vy, out double vz)
    {
        vx = FieldSampling.Trilinear(xValues, in grid, x, y, z, BoundaryPolicy.Zero, 0.0);
        vy = FieldSampling.Trilinear(yValues, in grid, x, y, z, BoundaryPolicy.Zero, 0.0);
        vz = FieldSampling.Trilinear(zValues, in grid, x, y, z, BoundaryPolicy.Zero, 0.0);
    }

    /// <summary>任意 cm 点采样；默认越界返回正无穷（不静默夹取）。</summary>
    public Vec3d Sample(double x, double y, double z, BoundaryPolicy policy = BoundaryPolicy.Outside)
        => new(
            FieldSampling.Trilinear(X, Grid, x, y, z, policy),
            FieldSampling.Trilinear(Y, Grid, x, y, z, policy),
            FieldSampling.Trilinear(Z, Grid, x, y, z, policy));

    private static void Validate(double[] values, in Grid3 grid, string paramName)
    {
        if (values is null)
            throw new ArgumentNullException(paramName);
        if (values.Length != grid.Total)
            throw new ArgumentException($"分量长度 {values.Length} 必须等于格数 {grid.Total}", paramName);
    }
}
