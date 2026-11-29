namespace MathematicalAlgorithms.Fields;

/// <summary>标量场端口：任意 cm 点的逐点求值。世界层用实现类适配，数学算子只依赖本接口。</summary>
public interface IScalarField3
{
    /// <summary>任意 cm 点取值；越界语义由实现定义。</summary>
    double Sample(double x, double y, double z);
}

/// <summary>
/// 格心标量场视图：持有网格与逐点数组，采样统一委托给 <see cref="FieldSampling"/>。
/// <para>非热路径便利类型；每帧热路径直接持有 <see cref="ReadOnlySpan{T}"/> 调用采样核，
/// 不要为了一次采样构造本类型。</para>
/// </summary>
public readonly struct ScalarField3 : IScalarField3
{
    private readonly double[]? _values;

    public ScalarField3(in Grid3 grid, double[] values)
    {
        if (values is null)
            throw new ArgumentNullException(nameof(values));
        if (values.Length != grid.Total)
            throw new ArgumentException($"values 长度 {values.Length} 必须等于格数 {grid.Total}", nameof(values));
        Grid = grid;
        _values = values;
    }

    /// <summary>网格定义（<see langword="default"/> 时为零格）。</summary>
    public Grid3 Grid { get; }

    /// <summary>是否未初始化（<see langword="default"/> 构造）。</summary>
    public bool IsEmpty => _values is null;

    /// <summary>底层逐点数组（格心顺序，长度 = <see cref="Grid3.Total"/>）。</summary>
    public ReadOnlySpan<double> Values => _values;

    /// <summary>按格索引读取（带越界检查）。</summary>
    public double this[int ix, int iy, int iz]
        => RequireValues()[Grid.Index(ix, iy, iz)];

    /// <summary>任意 cm 点采样；默认越界返回正无穷（不静默夹取）。</summary>
    public double Sample(double x, double y, double z)
        => FieldSampling.Trilinear(Values, Grid, x, y, z, BoundaryPolicy.Outside);

    /// <summary>任意 cm 点采样（显式越界策略）。</summary>
    public double Sample(double x, double y, double z, BoundaryPolicy policy, double outside = double.PositiveInfinity)
        => FieldSampling.Trilinear(Values, Grid, x, y, z, policy, outside);

    private double[] RequireValues()
        => _values ?? throw new InvalidOperationException(
            "ScalarField3 未初始化（default）；请用 new ScalarField3(grid, values) 构造");
}
