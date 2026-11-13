#nullable enable

using System;

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// 载体表面着色数学（**唯一实现**）：HSV 基色、暖度/底色混合、sheen/边缘权重、色相剖面。
/// <para>Engine 的 HLSL 着色常量由本类嵌入（<c>SurfaceShader.PixelBody</c>），两侧不再各写字面量。</para>
/// <para>纯标量/BCL：无 System.Drawing，无载体类型。</para>
/// </summary>
public static class SurfaceShadingMath
{
    /// <summary>镜面指数（与 HLSL <c>pow(..., exp)</c> 同源）。</summary>
    public const float SpecularExponent = 12f;

    /// <summary>
    /// 镜面增益（与 HLSL <c>specular * gain</c> 同源）。
    /// <para>取值依据（参考图 B5 反算）：胶囊体 206~220、镜面峰 255 ⇒ 峰值需在体色上加
    /// Δ=(255−206)/255=0.192（最坏口径）。菲涅尔/边光项的几何因子 <c>pow(dot(n,h),12)</c>
    /// 在法线偏离镜像点 19.3° 时降到 0.5（<c>cos19.3°^12≈0.5</c>，指数 12 的半宽），
    /// 峰值肩部照度权重 <c>Shade≈0.7</c>（锚点径向衰减），故 gain ≥ 0.192/(0.5×0.7)=0.549 ⇒ 取 <c>0.55</c>。
    /// 0.35 时肩部只能加 0.35×0.5×0.7=0.123（≈31/255），参考的 255 饱和峰在肩区不可达。</para>
    /// <para>本常量只作用于引擎 Kind==8 的加法项；GDI/CSS 的峰值另受 <see cref="SheenPeak"/> 的 200 上限约束。</para>
    /// </summary>
    public const float SpecularGain = 0.55f;

    /// <summary>暖度混合上限（与 HLSL <c>Warmth * mix</c> 同源）。</summary>
    public const float WarmthMix = 0.35f;

    /// <summary>环境色混合权重（GDI+ 路径的 tint 偏置）。</summary>
    public const float TintMix = 0.15f;

    /// <summary>默认环境强度（帧未给出时使用；载体不再各自硬编码 0.18）。</summary>
    public const float AmbientBase = 0.18f;

    /// <summary>
    /// 数学角（0=右、90=上、逆时针）→ GDI 角（0=右、90=下、顺时针）。
    /// <para>载体换算唯一入口：GDI 侧禁止直接使用 <c>SurfaceLightState.Angle</c>。</para>
    /// </summary>
    public static float ToGdiAngle(float mathAngle) => WrapDegrees(360f - mathAngle);

    /// <summary>
    /// 数学角 → CSS 角（0=上、90=右、顺时针）。
    /// <para>载体换算唯一入口：CSS 侧禁止直接使用 <c>SurfaceLightState.Angle</c>。</para>
    /// </summary>
    public static float ToCssAngle(float mathAngle) => WrapDegrees(90f - mathAngle);

    /// <summary>角度归一化到 [0,360)。</summary>
    public static float WrapDegrees(float degrees)
    {
        var wrapped = degrees % 360f;
        return wrapped < 0f ? wrapped + 360f : wrapped;
    }

    /// <summary>RGB → HSV 色相（0..360；两载体环基色的同一取值口径）。</summary>
    public static float HueOf(int argb)
    {
        var (r, g, b) = RgbOf(argb);
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        if (delta <= 0) return 0f;

        float hue;
        if (max == r) hue = 60f * (((g - b) / (float)delta) % 6f);
        else if (max == g) hue = 60f * (((b - r) / (float)delta) + 2f);
        else hue = 60f * (((r - g) / (float)delta) + 4f);
        return hue < 0f ? hue + 360f : hue;
    }

    /// <summary>RGB → HSV 饱和度（0..1；用于区分彩色令牌与深档近白令牌）。</summary>
    public static float SaturationOf(int argb)
    {
        var (r, g, b) = RgbOf(argb);
        var max = Math.Max(r, Math.Max(g, b));
        if (max <= 0) return 0f;
        var min = Math.Min(r, Math.Min(g, b));
        return (max - min) / (float)max;
    }

    /// <summary>按时点暖度把颜色染向暖白（只调颜色，不改 alpha）。</summary>
    public static int Warm(int argb, float warmth)
    {
        if (warmth <= 0f) return argb;
        var (r, g, b) = RgbOf(argb);
        var t = Math.Clamp(warmth, 0f, 1f) * WarmthMix;
        return Pack(
            (argb >> 24) & 0xFF,
            (int)(r + (255 - r) * t),
            (int)(g + (224 - g) * t),
            (int)(b + (170 - b) * t));
    }

    /// <summary>高光色：暖度 + 环境色（无光场时只做暖度，保持声明值路径）。</summary>
    public static int LitColor(int argb, float warmth, int tintArgb, bool hasLight)
    {
        var lit = Warm(argb, warmth);
        if (!hasLight) return lit;

        var (lr, lg, lb) = RgbOf(lit);
        var (tr, tg, tb) = RgbOf(tintArgb);
        return Pack(
            (lit >> 24) & 0xFF,
            (int)Math.Round(lr * (1 - TintMix) + tr * TintMix),
            (int)Math.Round(lg * (1 - TintMix) + tg * TintMix),
            (int)Math.Round(lb * (1 - TintMix) + tb * TintMix));
    }

    /// <summary>
    /// 镜面增益曲线（0.25 基础 + 0.75 × 镜面权重）：sheen 峰值与 CSS <c>--sl-tint</c> 的**同一口径**。
    /// <para>唯一实现：两载体不再各自写 <c>0.25 + 0.75 * specular</c>（HTML 侧待迁到本方法）。</para>
    /// </summary>
    public static float SheenGain(float specular)
        => 0.25f + 0.75f * Math.Clamp(specular, 0f, 1f);

    /// <summary>
    /// 高光峰值：矩阵镜面权重决定强弱，声明 <paramref name="declaredStrength"/> 只作上限。
    /// <para>无光场（specular=0）⇒ 仍按 strength 保留静态路径；调用方以 shade/specular 传入。</para>
    /// </summary>
    public static int SheenPeak(float baseAlpha, float declaredStrength, float specular, float shade)
    {
        var gain = SheenGain(specular);
        var cap = Math.Clamp(declaredStrength, 0f, 1f);
        var lit = Math.Clamp(shade, 0f, 1f);
        return Math.Clamp((int)Math.Round(baseAlpha * gain * cap * lit), 0, 200);
    }

    /// <summary>单边高光 alpha（权重已由端口按最亮边归一到 1）。</summary>
    public static int EdgeAlpha(int peak, float weight)
        => Math.Clamp((int)Math.Round(peak * Math.Clamp(weight, 0f, 1f)), 0, 200);

    /// <summary>色相剖面停靠点的 alpha（peak × profile，0..255）。</summary>
    public static int SpectralStop(int peak, float profile)
        => Math.Clamp((int)Math.Round(peak * profile), 0, 255);

    private static (int R, int G, int B) RgbOf(int argb)
        => ((argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);

    private static int Pack(int alpha, int r, int g, int b)
        => unchecked(
            (Math.Clamp(alpha, 0, 255) << 24)
            | (Math.Clamp(r, 0, 255) << 16)
            | (Math.Clamp(g, 0, 255) << 8)
            | Math.Clamp(b, 0, 255));
}
