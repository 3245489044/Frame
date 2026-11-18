#nullable enable

using System;
using MathematicalAlgorithms.Lighting;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 玻璃像素尺度（无量纲强度 → 屏幕 DIP）：与 <c>SurfaceGlassCompositionMath</c> 同源，
/// 只作为参数搬运到执行端（内核不自带常量）。
/// </summary>
/// <param name="DispersionPixelScale">色散强度 1.0 对应的最大屏幕位移（DIP）。</param>
/// <param name="BevelRadiusRatio">倒角宽度相对圆角半径的比例。</param>
/// <param name="MinBevelPixels">倒角最小宽度（设备像素）。</param>
public readonly record struct SurfaceEvalGlassProfile(
    float DispersionPixelScale,
    float BevelRadiusRatio,
    float MinBevelPixels)
{
    /// <summary>唯一数值来源：<see cref="SurfaceGlassCompositionMath"/>（Frame 侧常量的单点）。</summary>
    public static SurfaceEvalGlassProfile FromCompositionMath() => new(
        SurfaceGlassCompositionMath.DispersionPixelScale,
        SurfaceGlassCompositionMath.BevelRadiusRatio,
        SurfaceGlassCompositionMath.MinBevelPixels);
}

/// <summary>
/// 整屏求值的光学参数（构造期定值，逐帧不变）：只搬运到端口，Frame 不自算任何公式。
/// <para>新增 <see cref="OpticalVersion"/>（M1 光学场快照代数）：求值侧可在运行期判断「我当前使用的
/// 体积来自光学场的哪一代」，用于后续像素路径灰度开关与健康快照对齐。</para>
/// </summary>
/// <param name="IncidentSinTheta">视线入射角正弦（[0,1]；0 = 正视）。</param>
/// <param name="SigmaPerDepthDip">深度→核宽系数（1/DIP；0 = 不做深度模糊）。</param>
/// <param name="BlurBands">深度模糊带数 B（1..4；预算门 §6.5）。</param>
public readonly record struct SurfaceEvalParameters(
    float IncidentSinTheta, float SigmaPerDepthDip, int BlurBands)
{
    /// <summary>模糊带数上限（设计 §6.5 的预算门：B ≤ 4）。</summary>
    public const int MaxBlurBands = 4;

    /// <summary>玻璃像素尺度（默认取 <see cref="SurfaceGlassCompositionMath"/>，禁各端自写常量）。</summary>
    public SurfaceEvalGlassProfile GlassProfile { get; init; } = SurfaceEvalGlassProfile.FromCompositionMath();

    /// <summary>
    /// 本代体积所属的光学场快照代数（M1+ 引入；-1 = 无光学场 / 旧管线 / 纯旁带构造）。
    /// <para>求值侧只做原样搬运，Frame 不自算；与 <c>ISurfaceOpticalField.Version</c> 同源同拍。</para>
    /// </summary>
    public long OpticalVersion { get; init; } = -1;

    /// <summary>默认参数：正视、无深度模糊、单带，无光学场代数。</summary>
    public static readonly SurfaceEvalParameters Default = new(0f, 0f, 1);

    /// <summary>边界校验（宿主输入 fail-fast；越界不得静默夹取）。</summary>
    public void Validate()
    {
        if (!float.IsFinite(IncidentSinTheta) || IncidentSinTheta < 0f || IncidentSinTheta > 1f)
            throw new ArgumentOutOfRangeException(
                nameof(IncidentSinTheta), $"入射角正弦须在 [0,1]（{IncidentSinTheta}）");

        if (!float.IsFinite(SigmaPerDepthDip) || SigmaPerDepthDip < 0f)
            throw new ArgumentOutOfRangeException(
                nameof(SigmaPerDepthDip), $"核宽系数必须为有限非负数（{SigmaPerDepthDip}）");

        if (BlurBands < 1 || BlurBands > MaxBlurBands)
            throw new ArgumentOutOfRangeException(
                nameof(BlurBands), $"模糊带数须在 [1,{MaxBlurBands}]（{BlurBands}）");
    }
}
