namespace Modules.Hardware.Shader;

/// <summary>HLSL 成员的类型类别（与 D3D 反射 <c>ShaderVariableClass</c> 一一对应）。</summary>
public enum HlslClass
{
    Scalar,
    Vector,
    Matrix,
}

/// <summary>HLSL 标量基类型（与 D3D 反射 <c>ShaderVariableType</c> 的 float/int/uint/bool 对应）。</summary>
public enum HlslScalar
{
    Float,
    Int,
    UInt,
    Bool,
}

/// <summary>
/// HLSL 类型的<b>布局事实</b>：类别 / 基类型 / 行 / 列，以及由此推出的字节大小与对齐。
/// <para>只描述布局，不描述语义；按名字取值由 <see cref="ConstantBufferData"/> 负责。</para>
/// </summary>
public sealed class HlslType
{
    private HlslType(HlslClass @class, HlslScalar scalar, int rows, int columns)
    {
        Class = @class;
        ScalarKind = scalar;
        Rows = rows;
        Columns = columns;
    }

    public HlslClass Class { get; }
    public HlslScalar ScalarKind { get; }
    public int Rows { get; }
    public int Columns { get; }

    /// <summary>HLSL 声明文本（如 <c>float3</c>、<c>row_major float4x4</c>）。</summary>
    public string HlslName => Class switch
    {
        HlslClass.Scalar => ScalarName,
        HlslClass.Vector => ScalarName + Columns,
        HlslClass.Matrix => (RowMajor ? "row_major " : "") + ScalarName + Columns + "x" + Rows,
        _ => throw new InvalidOperationException($"未知类型类别：{Class}"),
    };

    /// <summary>矩阵是否行主序。显式写出，避免依赖 HLSL 的 <c>column_major</c> 默认值（编译通过但数值错的经典来源）。</summary>
    public bool RowMajor => Class == HlslClass.Matrix;

    /// <summary>在常量缓冲/结构体中的字节占用（矩阵按每行 16 字节计）。</summary>
    public int ByteSize => Class switch
    {
        HlslClass.Scalar => 4,
        HlslClass.Vector => Columns * 4,
        HlslClass.Matrix => Rows * 16,
        _ => throw new InvalidOperationException($"未知类型类别：{Class}"),
    };

    private string ScalarName => ScalarKind switch
    {
        HlslScalar.Float => "float",
        HlslScalar.Int => "int",
        HlslScalar.UInt => "uint",
        HlslScalar.Bool => "bool",
        _ => throw new InvalidOperationException($"未知标量类型：{ScalarKind}"),
    };

    public static readonly HlslType Float = new(HlslClass.Scalar, HlslScalar.Float, 1, 1);
    public static readonly HlslType Int = new(HlslClass.Scalar, HlslScalar.Int, 1, 1);
    public static readonly HlslType UInt = new(HlslClass.Scalar, HlslScalar.UInt, 1, 1);

    /// <summary>浮点向量（<paramref name="components"/> ∈ 2..4）。</summary>
    public static HlslType Vector(int components) => Vector(HlslScalar.Float, components);

    public static HlslType Vector(HlslScalar scalar, int components)
    {
        if (components is < 2 or > 4)
            throw new ArgumentOutOfRangeException(nameof(components), components, "HLSL 向量分量数必须为 2..4");
        return new HlslType(HlslClass.Vector, scalar, 1, components);
    }

    /// <summary>行主序矩阵（每行不超过 4 个分量，每行占 16 字节）。</summary>
    public static HlslType RowMajorMatrix(int rows, int columns = 4)
    {
        if (columns is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(columns), columns, "HLSL 矩阵列数必须为 1..4");
        if (rows is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(rows), rows, "HLSL 矩阵行数必须为 1..4");
        return new HlslType(HlslClass.Matrix, HlslScalar.Float, rows, columns);
    }

    public static readonly HlslType Float2 = Vector(2);
    public static readonly HlslType Float3 = Vector(3);
    public static readonly HlslType Float4 = Vector(4);
    public static readonly HlslType Matrix4x4 = RowMajorMatrix(4);

    /// <summary>与另一类型是否逐项一致（类别 / 基类型 / 行 / 列）——布局比对与写值校验的唯一判据。</summary>
    public bool IsSameAs(HlslType other)
        => Class == other.Class && Rows == other.Rows
           && Columns == other.Columns && ScalarKind == other.ScalarKind;

    public override string ToString() => HlslName;
}
