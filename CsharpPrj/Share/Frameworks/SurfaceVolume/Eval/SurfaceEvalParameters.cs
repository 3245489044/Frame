#nullable enable

using System;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 整屏求值的光学参数（构造期定值，逐帧不变）：只搬运到端口，Frame 不自算任何公式。
/// </summary>
/// <param name="IncidentSinTheta">视线入射角正弦（[0,1]；0 = 正视）。</param>
/// <param name="SigmaPerDepthDip">深度→核宽系数（1/DIP；0 = 不做深度模糊）。</param>
/// <param name="BlurBands">深度模糊带数 B（1..4；预算门 §6.5）。</param>
public readonly record struct SurfaceEvalParameters(
    float IncidentSinTheta, float SigmaPerDepthDip, int BlurBands)
{
    /// <summary>模糊带数上限（设计 §6.5 的预算门：B ≤ 4）。</summary>
    public const int MaxBlurBands = 4;

    /// <summary>默认参数：正视、无深度模糊、单带。</summary>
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
