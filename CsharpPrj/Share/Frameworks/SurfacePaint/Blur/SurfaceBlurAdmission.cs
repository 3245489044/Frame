#nullable enable

using System;

namespace Share.SurfacePaint.Blur;

/// <summary>
/// 模糊准入（活路径的唯一闸门）：先钳 σ，再按「本次要模糊的像素量」决定是否允许现算。
/// <para>为什么需要：背板每拍可能整窗图，逐卡现算模糊会把 UI 线程拖成 O(卡数 × 整窗面积)；
/// 准入在进入 <c>SurfaceRaster.Blur</c> 之前拒绝病态像素量，失败带原因码，不静默降档。</para>
/// </summary>
internal static class SurfaceBlurAdmission
{
    /// <summary>单次模糊允许的最大像素量（宽×高）。典型窗口远低于此值；超过即视为病态声明。</summary>
    public const long MaxBlurPixels = 16L * 1024 * 1024;

    /// <summary>准入结论：σ=0（或非法）时拒绝。</summary>
    public const string ReasonDisabled = "blur-disabled";

    /// <summary>准入结论：像素量超过 <see cref="MaxBlurPixels"/>。</summary>
    public const string ReasonPixels = "blur-pixels-over-budget";

    /// <summary>准入结论：σ 被绝对安全上限钳制。</summary>
    public const string ReasonClamped = "blur-clamped";

    /// <summary>准入结论：允许现算。</summary>
    public const string ReasonAdmitted = "blur-admitted";

    /// <summary>
    /// 判定一次模糊是否准入（像素量 + σ 上限）。
    /// </summary>
    /// <param name="width">待模糊位图宽（像素）。</param>
    /// <param name="height">待模糊位图高（像素）。</param>
    /// <param name="sigmaDip">请求的 σ（DIP）。</param>
    /// <param name="dpiScale">DPI 比例（≤0 或非有限 ⇒ 1）。</param>
    /// <param name="admittedSigmaDip">准入后的 σ（DIP）；拒绝时为 0。</param>
    /// <param name="reason">原因码。</param>
    public static bool TryAdmit(
        int width, int height, float sigmaDip, float dpiScale,
        out float admittedSigmaDip, out string reason)
    {
        admittedSigmaDip = 0f;
        var sigma = float.IsFinite(sigmaDip) && sigmaDip > 0f ? sigmaDip : 0f;
        if (sigma <= 0f || width <= 0 || height <= 0)
        {
            reason = ReasonDisabled;
            return false;
        }

        if ((long)width * height > MaxBlurPixels)
        {
            reason = ReasonPixels;
            return false;
        }

        var cap = SurfaceBlurRecipeMath.MaxBlurSigmaDip;
        admittedSigmaDip = Math.Min(sigma, cap);
        reason = admittedSigmaDip < sigma ? ReasonClamped : ReasonAdmitted;
        return true;
    }
}
