using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 一次采样的光学量（唯一载体；CPU/GPU 同字段）。
/// <para>单位：<see cref="SigmaPerDip"/> 为 1/DIP，<see cref="ThicknessDip"/> 与
/// <see cref="BlurSigmaDip"/> 为 DIP，<see cref="Ior"/> 无量纲，<see cref="Tint"/> 为线性光。</para>
/// </summary>
public readonly record struct SurfaceOpticalSample(
    float SigmaPerDip,
    float ThicknessDip,
    float Ior,
    SurfaceVolumeTint Tint,
    float BlurSigmaDip,
    float FresnelStrength,
    float DispersionStrength,
    SurfaceOpticalFlags Flags)
{
    /// <summary>是否介质（厚度 &gt; 0 且消光 &gt; 0）。</summary>
    public bool IsMedium => ThicknessDip > 0f && SigmaPerDip > 0f;
}
