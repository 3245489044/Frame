#nullable enable

using System;
using UiBackend;

namespace Share.SurfacePaint.Blur;

/// <summary>预算 → 模糊配方的数值结论（与帧预算四上限逐项对应）。</summary>
/// <param name="DownsampleDivisor">降采样倍率（2/4/8）。</param>
/// <param name="TapCount">单趟高斯 tap 数（3/5/9）。</param>
/// <param name="StepTexels">采样步长（降采样后 texel）。</param>
/// <param name="MinIntervalMs">重算最小间隔（毫秒；≤0 = 不节流）。</param>
internal readonly record struct SurfaceBlurRecipeValues(
    int DownsampleDivisor,
    int TapCount,
    float StepTexels,
    int MinIntervalMs);

/// <summary>
/// 预算 → 配方的纯函数（**本程序集的唯一配方**）：消费 <see cref="SurfaceFrameBudget"/> 的四个上限，
/// 降级只动倍率/tap，σ 不在此处被偷降。
/// <para>为什么与 Engine 的 <c>SurfaceBlurRecipe</c> 并存：两者分属二进制边界（Frame 不引用 Engine、
/// Engine 不引用 Plate），本类型只服务 Frame 侧 CPU 模糊；数值与 Engine 配方保持同式，改式须两侧同时改。</para>
/// </summary>
internal static class SurfaceBlurRecipeMath
{
    /// <summary>模糊 σ 的绝对安全上限（DIP）：防 NaN/病态声明；正常运行由 <c>budget.MaxBlurSigma</c> 先钳。</summary>
    public const float MaxBlurSigmaDip = 32f;

    /// <summary>DIP → 像素的 σ 换算系数（= 1，100%/150% DPI 两侧同口径）。</summary>
    public const float SigmaDipToPixelRatio = 1f;

    /// <summary>最小 tap 数。</summary>
    public const int MinTapCount = 3;

    /// <summary>最大 tap 数。</summary>
    public const int MaxTapCount = 9;

    /// <summary>最大降采样倍率。</summary>
    public const int MaxDownsampleDivisor = 8;

    /// <summary>单步最大 texel 数（超过会出现可见带状）。</summary>
    public const float MaxStepTexels = 3f;

    /// <summary>单步最小 texel 数（低于它模糊不如不模糊）。</summary>
    public const float MinStepTexels = 0.5f;

    /// <summary>σ（DIP）→ σ（像素）的唯一换算（DIP 与 DPI 都先净化）。</summary>
    /// <param name="sigmaDip">模糊 σ（DIP）。</param>
    /// <param name="dpiScale">DPI / 96（≤0 或非有限 ⇒ 1）。</param>
    public static float SigmaToPixels(float sigmaDip, float dpiScale)
    {
        var scale = dpiScale > 0f && float.IsFinite(dpiScale) ? dpiScale : 1f;
        var sigma = float.IsFinite(sigmaDip) && sigmaDip > 0f ? sigmaDip : 0f;
        return sigma * scale * SigmaDipToPixelRatio;
    }

    /// <summary>核自身标准差（以降采样后 texel 计）：σ = 0.24 × tap，下限 0.65。</summary>
    /// <param name="tapCount">tap 数。</param>
    public static float KernelSigma(int tapCount)
        => Math.Max(0.65f, 0.24f * Math.Clamp(tapCount, MinTapCount, MaxTapCount));

    /// <summary>
    /// σ（像素）+ 预算 → 配方。四个上限各自在此被消费：
    /// <c>MaxPixels</c> / <c>MaxReadbackLatencyMs</c> 超限 ⇒ 倍率抬一档、tap 减 2；<c>IntervalMs</c> ⇒ 节流窗口。
    /// </summary>
    /// <param name="sigmaPixels">已钳制的 σ（像素）。</param>
    /// <param name="budget">帧预算。</param>
    /// <param name="viewportPixels">视口像素数（宽×高；≤0 ⇒ 不参与判定）。</param>
    /// <param name="readbackLatencyMs">平滑后的回读延迟（毫秒；≤0 ⇒ 不参与判定）。</param>
    public static SurfaceBlurRecipeValues Resolve(
        float sigmaPixels, in SurfaceFrameBudget budget, int viewportPixels, double readbackLatencyMs)
    {
        var sigma = float.IsFinite(sigmaPixels) && sigmaPixels > 0f ? sigmaPixels : 0f;
        var taps = sigma <= 10f ? 3 : sigma <= 20f ? 5 : MaxTapCount;
        var divisor = ChooseDivisor(sigma, taps);

        if (budget.MaxPixels > 0 && viewportPixels > budget.MaxPixels)
        {
            divisor = Math.Min(MaxDownsampleDivisor, divisor * 2);
            taps = Math.Max(MinTapCount, taps - 2);
        }

        if (budget.MaxReadbackLatencyMs > 0 && readbackLatencyMs > budget.MaxReadbackLatencyMs)
        {
            divisor = Math.Min(MaxDownsampleDivisor, divisor * 2);
            taps = Math.Max(MinTapCount, taps - 2);
        }

        var step = Math.Clamp(sigma / (divisor * KernelSigma(taps)), MinStepTexels, MaxStepTexels);
        return new SurfaceBlurRecipeValues(divisor, taps, step, Math.Max(0, budget.IntervalMs));
    }

    private static int ChooseDivisor(float sigmaPixels, int taps)
    {
        // 从小到大找第一个「步长 ≤ MaxStepTexels」的倍率：σ 越宽，倍率越粗。
        var divisor = 2;
        while (divisor < MaxDownsampleDivisor
               && sigmaPixels / (divisor * KernelSigma(taps)) > MaxStepTexels)
        {
            divisor *= 2;
        }

        return divisor;
    }
}
