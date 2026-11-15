#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 壁纸观感度量（**唯一公式源**，纯函数）：亮度、细节度阈值、自适应压暗。
/// <para>为什么集中在这里：细节度阈值与「声明值 + 有界叠加」的压暗公式都要能被外部复算；
/// 散在解码器/场景两处会让「阈值改了但判据没改」无法归因（«axioms:Strategy.SingleImplementation»）。</para>
/// </summary>
public static class SurfaceWallpaperMetrics
{
    /// <summary>细节度低于此值 ⇒ 记 <c>flat</c>（玻璃效果会减弱）。</summary>
    public const float FlatDetailThreshold = 0.02f;

    /// <summary>压暗自适应增益（每单位亮度偏差对应的 dim 增量）。</summary>
    public const float DimAdaptiveGain = 0.25f;

    /// <summary>压暗自适应的有界幅度（不覆盖声明值，只做 ±该值的叠加）。</summary>
    public const float DimAdaptiveLimit = 0.15f;

    /// <summary>压暗上限（与令牌 clamp 同界）。</summary>
    public const float DimMax = 0.60f;

    /// <summary>Rec.601 亮度（0..1）。</summary>
    /// <param name="color">颜色。</param>
    public static float Luma(Color color)
        => (0.299f * color.R + 0.587f * color.G + 0.114f * color.B) / 255f;

    /// <summary>
    /// 自适应压暗（**可复算**）：以声明值为基，亮图加暗、暗图减暗，增量有界。
    /// <para>公式：Δ = clamp(-<see cref="DimAdaptiveGain"/>·(luma-0.5), ±<see cref="DimAdaptiveLimit"/>)；
    /// 结果 = clamp(declared + Δ, 0, <see cref="DimMax"/>)。</para>
    /// </summary>
    /// <param name="declared">令牌 <c>page_wallpaper_dim</c> 声明值。</param>
    /// <param name="luma">图片平均亮度 0..1。</param>
    public static float EffectiveDim(float declared, float luma)
    {
        var delta = Math.Clamp(-DimAdaptiveGain * (luma - 0.5f), -DimAdaptiveLimit, DimAdaptiveLimit);
        return Math.Clamp(declared + delta, 0f, DimMax);
    }
}
