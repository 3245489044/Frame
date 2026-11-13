#nullable enable

using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 受保护区域（屏幕 DIP 矩形）：体积求值时**不得覆写**的屏幕区域。
/// <para><b>唯一来源是继承卡</b>：继承卡不产面也不产体积，像素来自父卡已烘面；而 D≥2 覆写只由
/// 「页场底图 + 体积贡献」重算，区域内的继承面会被整块抹掉（静默湮灭）。因此整窗组合点必须把这些矩形
/// 随代次一起发布，求值端遇到与其相交的 D≥2 tile 必须**显式拒绝该 tile**（保留已烘像素），不得覆写。
/// </para>
/// <para><b>不许用零厚恒等元体积代替本记录</b>：恒等元是「候选」而不是内容面，拿它冒充会把继承面换成页场。</para>
/// <para>坐标域与 <see cref="VolumeModel"/> 的矩形一致（屏幕 DIP、含边界），交集判定才不需要换算。</para>
/// </summary>
public readonly record struct SurfaceVolumeProtectedRegion
{
    /// <summary>左界（DIP，含边界）。</summary>
    public float MinXDip { get; init; }

    /// <summary>上界（DIP，含边界）。</summary>
    public float MinYDip { get; init; }

    /// <summary>右界（DIP，含边界）。</summary>
    public float MaxXDip { get; init; }

    /// <summary>下界（DIP，含边界）。</summary>
    public float MaxYDip { get; init; }

    /// <summary>区域主体（卡的稳定 key）：报告里用它定位是哪张继承卡（可空 = 未命名）。</summary>
    public string? Subject { get; init; }

    /// <summary>退化矩形（宽或高不为正）：不保护任何像素。</summary>
    public bool IsEmpty => !(MaxXDip > MinXDip) || !(MaxYDip > MinYDip);

    /// <summary>与屏幕 DIP 矩形是否相交（含边界；空区域恒 false）。</summary>
    public bool Intersects(float minXDip, float minYDip, float maxXDip, float maxYDip)
        => !IsEmpty && MinXDip <= maxXDip && minXDip <= MaxXDip
                    && MinYDip <= maxYDip && minYDip <= MaxYDip;

    /// <summary>
    /// 与体积的外接矩形是否相交（含边界）。
    /// <para>按外接矩形判定 ⇒ 只可能多报（圆角处的角点也被算作相交），不会漏报；用于「必须先报出来」的判定。</para>
    /// </summary>
    public bool Intersects(in VolumeModel volume)
        => Intersects(volume.MinXDip, volume.MinYDip, volume.MaxXDip, volume.MaxYDip);
}
