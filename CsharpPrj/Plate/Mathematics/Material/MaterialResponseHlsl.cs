#nullable enable

using System;
using System.Globalization;
using System.Text;

namespace MathematicalAlgorithms.Material;

/// <summary>
/// 响应矩阵的 HLSL 导出（<b>唯一</b>发射点）：权重常量表 + 组合律正文。
/// <para>只搬数据与同源算法：Scene 的 <c>VoxelInjection</c> 整段转发本类，着色器内不再手写第二份系数或第二套组合律。</para>
/// <para>相同权重必须产出逐字节相同的文本（浮点输出不做位数截断，避免 GPU≠CPU）。</para>
/// </summary>
public static class MaterialResponseHlsl
{
    /// <summary>每行权重拆成几个 <c>float4</c>（7 轴 + bias = 8 个 float = 2 个 float4）。</summary>
    public const int VectorsPerRow = 2;

    /// <summary>权重常量段：<c>RwTableStride</c> / <c>RwRowStride</c> / <c>Rw[]</c>。</summary>
    public static string Weights(ReadOnlySpan<float> weights)
    {
        if (weights.Length != MaterialResponseMatrix.WeightCount)
            throw new ArgumentException(
                $"响应表权重长度须为 {MaterialResponseMatrix.WeightCount}，实际 {weights.Length}", nameof(weights));

        var rows = MaterialResponseMatrix.TableCount * MaterialResponseMatrix.RowCount;
        var sb = new StringBuilder();
        sb.AppendLine("// 响应表权重（声明面 [Matrix] Response0..3；每表 4 行 × (4 基础通道 + 3 能量通道 + bias)）");
        sb.Append("static const int RwTableStride = ")
          .Append(MaterialResponseMatrix.RowCount * VectorsPerRow).AppendLine(";");
        sb.Append("static const int RwRowStride = ").Append(VectorsPerRow).AppendLine(";");
        sb.Append("static const float4 Rw[").Append(rows * VectorsPerRow).AppendLine("] = {");

        for (var table = 0; table < MaterialResponseMatrix.TableCount; table++)
        for (var row = 0; row < MaterialResponseMatrix.RowCount; row++)
        {
            var offset = (table * MaterialResponseMatrix.RowCount + row) * MaterialResponseMatrix.Stride;
            sb.Append("    float4(").Append(Float(weights[offset])).Append(", ")
              .Append(Float(weights[offset + 1])).Append(", ")
              .Append(Float(weights[offset + 2])).Append(", ")
              .Append(Float(weights[offset + 3])).Append("), float4(")
              .Append(Float(weights[offset + 4])).Append(", ")
              .Append(Float(weights[offset + 5])).Append(", ")
              .Append(Float(weights[offset + 6])).Append(", ")
              .Append(Float(weights[offset + 7])).AppendLine("),");
        }

        sb.AppendLine("};");
        return sb.ToString();
    }

    /// <summary>
    /// 组合律正文（与 <see cref="MaterialResponseMatrix.Evaluate(MaterialMicro)"/> 同式）：
    /// <c>MaterialBlendMicro</c>（VoxelValue→MicroState）+ <c>ComputeMacro</c>（MicroState→MacroState）。
    /// </summary>
    public const string Law = """
        // 组合律（Frame 单源：MathematicalAlgorithms.Material.MaterialResponseMatrix）
        Micro LerpMicro(Micro a, Micro b, float t)
        {
            Micro r;
            r.m = lerp(a.m, b.m, t);
            r.b = lerp(a.b, b.b, t);
            r.f = lerp(a.f, b.f, t);
            r.v = lerp(a.v, b.v, t);
            r.e0 = lerp(a.e0, b.e0, t);
            r.e1 = lerp(a.e1, b.e1, t);
            r.e2 = lerp(a.e2, b.e2, t);
            return r;
        }

        // 连续值（节点对 + blend）→ 材质：blend=0 或同节点直接取 A。
        Micro MaterialBlendMicro(Micro a, Micro b, uint nodeA, uint nodeB, uint blend)
        {
            if (blend == 0u || nodeA == nodeB) return a;
            return LerpMicro(a, b, (float)blend / 255.0);
        }

        // 单张响应表的一行：bias + Σ(基础通道权重·x) + Σ(能量通道权重·e)
        float RowValue(int table, int row, float4 x4, float3 xe)
        {
            int i = table * RwTableStride + row * RwRowStride;
            float4 a = Rw[i];
            float4 b = Rw[i + 1];
            return a.x * x4.x + a.y * x4.y + a.z * x4.z + a.w * x4.w
                 + b.x * xe.x + b.y * xe.y + b.z * xe.z + b.w;
        }

        // 四张表按 E 通道门控组合，颜色钳位 0..1。
        float4 ComputeMacro(Micro s)
        {
            float4 x4 = float4(s.m, s.b, s.f, s.v);
            float3 xe = float3(s.e0, s.e1, s.e2);

            float d0 = RowValue(0, 0, x4, xe);
            float d1 = RowValue(1, 0, x4, xe);
            float d2 = RowValue(2, 0, x4, xe);
            float d3 = RowValue(3, 0, x4, xe);

            float r0 = RowValue(0, 1, x4, xe);
            float r1 = RowValue(1, 1, x4, xe);
            float r2 = RowValue(2, 1, x4, xe);
            float r3 = RowValue(3, 1, x4, xe);

            float g0 = RowValue(0, 2, x4, xe);
            float g1 = RowValue(1, 2, x4, xe);
            float g2 = RowValue(2, 2, x4, xe);
            float g3 = RowValue(3, 2, x4, xe);

            float b0 = RowValue(0, 3, x4, xe);
            float b1 = RowValue(1, 3, x4, xe);
            float b2 = RowValue(2, 3, x4, xe);
            float b3 = RowValue(3, 3, x4, xe);

            float density = d0 + s.e0 * d1 + s.e1 * d2 + s.e2 * d3;
            float red = saturate(r0 + s.e0 * r1 + s.e1 * r2 + s.e2 * r3);
            float green = saturate(g0 + s.e0 * g1 + s.e1 * g2 + s.e2 * g3);
            float blue = saturate(b0 + s.e0 * b1 + s.e1 * b2 + s.e2 * b3);

            return float4(red, green, blue, density);
        }
        """;

    /// <summary>浮点常量输出：不截断位数（截断会让 GPU 值与 CPU 值不等）。</summary>
    private static string Float(float value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        return text.Contains('.') || text.Contains('e') || text.Contains('E') ? text : text + ".0";
    }
}
