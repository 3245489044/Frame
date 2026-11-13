using System;
using System.Text;

namespace Modules.Hardware.Shader;

/// <summary>
/// 全屏阶段片段的<b>唯一来源</b>：产品着色器只引用本类输出，不再各自持有正文副本。
/// <para>只发射 HLSL 文本与几何常量；常量缓冲字段名（<c>Rect</c>/<c>ViewportW</c> 等）由产品正文自带，本类不感知。</para>
/// </summary>
public static class FullScreenFragments
{
    /// <summary><c>SV_VertexID</c> 展开的 6 角点（[0,1] 像素空间；顺序即两次三角剖分）。</summary>
    public const string UnitQuadCorners =
        "float2(0, 0), float2(1, 0), float2(0, 1), float2(1, 0), float2(1, 1), float2(0, 1)";

    /// <summary>
    /// 单个全屏三角（<c>SV_VertexID</c>）：uv ∈ [0,2]，经裁剪覆盖整个 NDC。
    /// <paramref name="uvInterpolant"/> 非空时以 TEXCOORD0 输出同名的屏幕 UV。
    /// </summary>
    public static string TriangleVertex(string? uvInterpolant = null)
    {
        var body = new StringBuilder()
            .AppendLine("struct VSOutput")
            .AppendLine("{")
            .AppendLine("    float4 position : SV_POSITION;");

        if (uvInterpolant is not null)
            body.AppendLine($"    float2 {uvInterpolant} : TEXCOORD0;");

        body.AppendLine("};")
            .AppendLine()
            .AppendLine("VSOutput VSMain(uint id : SV_VertexID)")
            .AppendLine("{")
            .AppendLine("    float2 uv = float2((id << 1) & 2, id & 2);")
            .AppendLine("    VSOutput output;")
            .AppendLine("    output.position = float4(uv * 2.0 - 1.0, 0.0, 1.0);");

        if (uvInterpolant is not null)
            body.AppendLine($"    output.{uvInterpolant} = uv;");

        body.AppendLine("    return output;")
            .AppendLine("}");

        return body.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>显式 <c>POSITION</c> 输入的 6 顶点全屏四边形（NDC 直接落屏，uv 上下翻转以对齐纹理）。</summary>
    public static string PositionQuadVertex() => """
        struct VSInput { float3 position : POSITION; };
        struct PSInput { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
        PSInput VSMain(VSInput input)
        {
            PSInput output;
            output.position = float4(input.position, 1.0);
            output.uv = float2(input.position.x * 0.5 + 0.5, 1.0 - (input.position.y * 0.5 + 0.5));
            return output;
        }
        """;
}

/// <summary>图集常量发射：数值由宿主常量给出，HLSL 正文不再出现第二份字面量。</summary>
public static class AtlasFragment
{
    /// <summary>生成 <c>ATLAS_COLUMNS</c> / <c>TILE_WORLD_SIZE</c> 两条宏（浮点形态，供 HLSL 除法使用）。</summary>
    public static string ConstantMacros(int atlasColumns, int tileWorldSize)
        => FormattableString.Invariant(
            $"#define ATLAS_COLUMNS {atlasColumns}.0\n#define TILE_WORLD_SIZE {tileWorldSize}.0");
}
