using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 一帧里一条「卡 → 光学场」输入（单位 DIP；不含载体类型）。
/// <para>前端只回答「哪些卡、什么材质、屏幕哪块」；材质默认值必须在前端解析完成，
/// 光学量（<see cref="SigmaPerDip"/>/<see cref="BlurSigmaDip"/>/<see cref="FresnelStrength"/>/
/// <see cref="DispersionStrength"/>）为 <c>null</c> 表示未声明，由 Hub 判
/// <see cref="SurfaceFieldEmptyReason.MaterialOpticsMissing"/>，禁猜值。</para>
/// <para><see cref="Order"/> 是卡内层序（<c>OrderedRank</c>），只用于稀疏覆盖寻址与并列裁决，
/// 不是第二个 z 真值。</para>
/// </summary>
public readonly record struct SurfaceOpticalCard(
    string CardKey,
    string VoxelNode,
    string MaterialId,
    float MinXDip,
    float MinYDip,
    float MaxXDip,
    float MaxYDip,
    float NearDepthDip,
    float ThicknessDip,
    float CornerRadiusDip,
    int FaceId,
    int Order,
    float? Ior,
    SurfaceVolumeTint Tint,
    float? SigmaPerDip,
    float? BlurSigmaDip,
    float? FresnelStrength,
    float? DispersionStrength,
    SurfaceVolumePolicy Policy);
