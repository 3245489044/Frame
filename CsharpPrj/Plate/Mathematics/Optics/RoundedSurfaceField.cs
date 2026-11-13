#nullable enable

using System;

namespace MathematicalAlgorithms.Optics;

/// <summary>
/// 圆角矩形的解析厚度场（**唯一实现**）：内距 SDF + 边缘收薄 + 板厚取小。
/// <para>厚度 <c>t(u) = min(厚度, 2√(r²−(r−u)²))</c>，<c>u</c> 为到边内距；<c>u=0 ⇒ 0</c>（轮廓处介质收尽），
/// <c>u ≥ r ⇒ 厚度</c>（进入平板区）。这是「边缘更薄」的唯一来源。</para>
/// <para><b>GPU 镜像</b>：HLSL <c>ThicknessNormal</c> 按本式逐字镜像（着色器不能引用 C#）；改本类须同步该正文，
/// 两者一致性由 <c>SurfaceShadingParity</c> 一类对拍用例守。</para>
/// </summary>
public readonly record struct RoundedSurfaceField(
    float MinXDip,
    float MinYDip,
    float MaxXDip,
    float MaxYDip,
    float CornerRadiusDip,
    float ThicknessDip)
{
    /// <summary>矩形宽（DIP）。</summary>
    public float WidthDip => MaxXDip - MinXDip;

    /// <summary>矩形高（DIP）。</summary>
    public float HeightDip => MaxYDip - MinYDip;

    /// <summary>到圆角矩形边界的内距（DIP；&lt;0 = 在体外）。唯一 SDF 实现，厚度场与覆盖共用。</summary>
    /// <param name="x">屏幕 X（DIP）。</param>
    /// <param name="y">屏幕 Y（DIP）。</param>
    public float InsideDistanceDip(float x, float y)
    {
        var r = Math.Clamp(CornerRadiusDip, 0f, MathF.Min(WidthDip, HeightDip) * 0.5f);
        var cx = (MinXDip + MaxXDip) * 0.5f;
        var cy = (MinYDip + MaxYDip) * 0.5f;
        var qx = MathF.Abs(x - cx) - (WidthDip * 0.5f - r);
        var qy = MathF.Abs(y - cy) - (HeightDip * 0.5f - r);
        var ox = MathF.Max(qx, 0f);
        var oy = MathF.Max(qy, 0f);
        var sdf = MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0f) - r;
        return -sdf;
    }

    /// <summary>
    /// 圆角收边厚度（DIP）：<c>t(u)=2√(r²−(r−u)²)</c>，<paramref name="distanceToEdgeDip"/> 为到边距离。
    /// <para><c>r ≤ 0 ⇒ 0</c>（无收边公式）；u 夹到 <c>[0, r]</c>，故 <c>u ≥ r ⇒ 2r</c>。</para>
    /// </summary>
    /// <param name="distanceToEdgeDip">到边内距（DIP）。</param>
    /// <param name="cornerRadiusDip">圆角半径（DIP）。</param>
    public static float EdgeThicknessDip(float distanceToEdgeDip, float cornerRadiusDip)
    {
        if (cornerRadiusDip <= 0f) return 0f;

        var u = Math.Clamp(distanceToEdgeDip, 0f, cornerRadiusDip);
        var d = cornerRadiusDip - u;
        return 2f * MathF.Sqrt(MathF.Max(0f, cornerRadiusDip * cornerRadiusDip - d * d));
    }

    /// <summary>该点的解析板厚（DIP）：体外或零厚 ⇒ 0；圆角带内按收边式收敛到 0。</summary>
    /// <param name="x">屏幕 X（DIP）。</param>
    /// <param name="y">屏幕 Y（DIP）。</param>
    public float ThicknessAtDip(float x, float y)
    {
        if (ThicknessDip <= 0f) return 0f;

        var u = InsideDistanceDip(x, y);
        if (u <= 0f) return 0f;

        if (CornerRadiusDip <= 0f) return ThicknessDip;

        return MathF.Min(ThicknessDip, EdgeThicknessDip(u, CornerRadiusDip));
    }
}
