using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 解析基底：一个不可变的卡级光学函数（几何 + 已解析光学参数），不逐格存储（O(卡数)）。
/// <para>基底不可变：卡参数变化 ⇒ 新基底对象，旧快照仍可读（无撕裂）。</para>
/// <para><see cref="Order"/> = 卡内层序（并列裁决）；共程判定只看
/// <see cref="NearDepthDip"/> + <see cref="ThicknessDip"/>，与层号无关。</para>
/// </summary>
public readonly record struct SurfaceOpticalBase(
    string CardKey,
    int FaceId,
    int Order,
    float MinXDip,
    float MinYDip,
    float MaxXDip,
    float MaxYDip,
    float NearDepthDip,
    float ThicknessDip,
    float CornerRadiusDip,
    float SigmaPerDip,
    float Ior,
    SurfaceVolumeTint Tint,
    float BlurSigmaDip,
    float FresnelStrength,
    float DispersionStrength,
    SurfaceVolumePolicy Policy)
{
    /// <summary>屏幕矩形内（含边界）。覆盖判定的唯一实现。</summary>
    public bool ContainsDip(float xDip, float yDip)
        => xDip >= MinXDip && xDip <= MaxXDip && yDip >= MinYDip && yDip <= MaxYDip;

    /// <summary>是否介质（零厚/零消光为恒等元，仍进候选但不参与积分）。</summary>
    public bool IsMedium => ThicknessDip > 0f && SigmaPerDip > 0f;

    /// <summary>本基底的采样投影（与 <see cref="Volumes"/> 派生同源）。</summary>
    public SurfaceOpticalSample ToSample()
    {
        var medium = IsMedium;
        return new SurfaceOpticalSample(
            SigmaPerDip,
            medium ? ThicknessDip : 0f,
            Ior,
            Tint,
            BlurSigmaDip,
            FresnelStrength,
            DispersionStrength,
            medium ? SurfaceOpticalFlags.IsMedium : SurfaceOpticalFlags.None);
    }
}
