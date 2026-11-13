#nullable enable

using System;

namespace MathematicalAlgorithms.Material;

/// <summary>
/// 7 维微观通道材质（顺序 m,b,f,v,e0,e1,e2，与声明面 MicroAxes 一致）。
/// <para>纯标量载体：不含任何引擎/载体类型，Engine 侧 <c>MicroState</c> 在此投影。</para>
/// </summary>
public readonly struct MaterialMicro : IEquatable<MaterialMicro>
{
    public readonly float M, B, F, V;
    public readonly float E0, E1, E2;

    public MaterialMicro(float m, float b, float f, float v, float e0 = 0f, float e1 = 0f, float e2 = 0f)
    {
        M = m; B = b; F = f; V = v;
        E0 = e0; E1 = e1; E2 = e2;
    }

    /// <summary>凸组合（t 钳位 0..1；与 HLSL <c>lerp</c> 同式，逐位可对拍）。</summary>
    public static MaterialMicro Lerp(in MaterialMicro a, in MaterialMicro b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new MaterialMicro(
            a.M + (b.M - a.M) * t, a.B + (b.B - a.B) * t,
            a.F + (b.F - a.F) * t, a.V + (b.V - a.V) * t,
            a.E0 + (b.E0 - a.E0) * t, a.E1 + (b.E1 - a.E1) * t,
            a.E2 + (b.E2 - a.E2) * t);
    }

    public bool Equals(MaterialMicro other) =>
        M == other.M && B == other.B && F == other.F && V == other.V &&
        E0 == other.E0 && E1 == other.E1 && E2 == other.E2;

    public override bool Equals(object? obj) => obj is MaterialMicro m && Equals(m);
    public override int GetHashCode() => HashCode.Combine(M, B, F, V, E0, E1, E2);
    public static bool operator ==(in MaterialMicro a, in MaterialMicro b) => a.Equals(b);
    public static bool operator !=(in MaterialMicro a, in MaterialMicro b) => !a.Equals(b);

    public override string ToString() => $"M={M:F2},B={B:F2},F={F:F2},V={V:F2} | E=({E0:F2},{E1:F2},{E2:F2})";
}

/// <summary>4 维宏观通道（density/red/green/blue；rgb 已钳位 0..1）。</summary>
public readonly struct MaterialMacro
{
    public readonly float Density, R, G, B;

    public MaterialMacro(float density, float r, float g, float b)
    {
        Density = density; R = r; G = g; B = b;
    }
}

/// <summary>
/// 微观 → 宏观的<b>唯一</b>仿射响应矩阵：4 表 × 4 行 × (7 轴 + bias)。
/// <para>组合律 <c>y = y0 + e0·y1 + e1·y2 + e2·y3</c>（颜色钳位 0..1）与权重表只在本类型定义一次；
/// CPU 直接调用 <see cref="Evaluate(MaterialMicro)"/>，GPU 读取同表的 HLSL 导出（<see cref="MaterialResponseHlsl"/>）。</para>
/// <para>累加序固定为「bias 先、轴序 m..e2 递增」：与改前 CPU 逐位一致；HLSL 的 <c>RowValue</c> 是同一法则的
/// float4 两段写法，差异仅浮点结合序（判据 ≤1e-6）。</para>
/// </summary>
public sealed class MaterialResponseMatrix
{
    /// <summary>响应表张数（按能量通道门控）。</summary>
    public const int TableCount = 4;

    /// <summary>每表输出行数（density/red/green/blue）。</summary>
    public const int RowCount = 4;

    /// <summary>微观轴数（m,b,f,v,e0,e1,e2）。</summary>
    public const int AxisCount = 7;

    /// <summary>每行占位：7 个轴权重 + 1 个 bias（末位）。</summary>
    public const int Stride = AxisCount + 1;

    /// <summary>权重总长（4 表 × 4 行 × 8）。GPU cb 行号数学契约，冻结不动。</summary>
    public const int WeightCount = TableCount * RowCount * Stride;

    /// <summary>混合权重满量（<c>VoxelValue.Blend</c> 的字节满量）。</summary>
    public const byte BlendMax = 255;

    private readonly float[] _weights;

    public MaterialResponseMatrix(ReadOnlySpan<float> weights)
    {
        if (weights.Length != WeightCount)
            throw new ArgumentException(
                $"响应表权重长度须为 {WeightCount}（{TableCount} 表 × {RowCount} 行 × ({AxisCount} 轴 + bias)），实际 {weights.Length}",
                nameof(weights));
        _weights = weights.ToArray();
    }

    /// <summary>权重快照（[table][row][axis|bias] 展平）；GPU 侧由同一快照注入。</summary>
    public float[] CopyWeights() => (float[])_weights.Clone();

    /// <summary>求值端口（唯一）：微观测度 → 宏观量。</summary>
    public MaterialMacro Evaluate(in MaterialMicro micro)
    {
        Span<float> x = stackalloc float[AxisCount];
        x[0] = micro.M;
        x[1] = micro.B;
        x[2] = micro.F;
        x[3] = micro.V;
        x[4] = micro.E0;
        x[5] = micro.E1;
        x[6] = micro.E2;

        var density = Row(0, 0, x) + micro.E0 * Row(1, 0, x) + micro.E1 * Row(2, 0, x) + micro.E2 * Row(3, 0, x);
        var red = Row(0, 1, x) + micro.E0 * Row(1, 1, x) + micro.E1 * Row(2, 1, x) + micro.E2 * Row(3, 1, x);
        var green = Row(0, 2, x) + micro.E0 * Row(1, 2, x) + micro.E1 * Row(2, 2, x) + micro.E2 * Row(3, 2, x);
        var blue = Row(0, 3, x) + micro.E0 * Row(1, 3, x) + micro.E1 * Row(2, 3, x) + micro.E2 * Row(3, 3, x);

        return new MaterialMacro(
            density,
            Math.Clamp(red, 0f, 1f),
            Math.Clamp(green, 0f, 1f),
            Math.Clamp(blue, 0f, 1f));
    }

    /// <summary>
    /// 组合律（唯一）：两个节点材质按 <paramref name="blend"/> 混合后再求值。
    /// <para>blend=0 或两侧材质相同 ⇒ 直接取 <paramref name="a"/>（与改前快路径逐位一致）。</para>
    /// </summary>
    public MaterialMacro Evaluate(in MaterialMicro a, in MaterialMicro b, byte blend)
    {
        if (blend == 0 || a.Equals(b)) return Evaluate(a);
        return Evaluate(MaterialMicro.Lerp(a, b, blend / (float)BlendMax));
    }

    private float Row(int table, int row, ReadOnlySpan<float> x)
    {
        var offset = (table * RowCount + row) * Stride;
        var sum = _weights[offset + AxisCount]; // bias
        for (var i = 0; i < AxisCount; i++)
            sum += _weights[offset + i] * x[i];
        return sum;
    }
}
