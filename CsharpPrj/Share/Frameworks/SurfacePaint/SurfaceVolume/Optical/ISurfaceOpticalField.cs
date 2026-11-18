using System;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 不可变光学场快照（后端唯一输入）。
/// <para><see cref="Version"/> 单调递增；不同版本不得混用。快照发布后不可变，读取侧无锁。</para>
/// </summary>
public interface ISurfaceOpticalField
{
    /// <summary>快照版本（每次内容变化 +1；未变化不推进）。</summary>
    long Version { get; }

    /// <summary>分辨率（DIP/cell 两域）。</summary>
    SurfaceFieldResolution Resolution { get; }

    /// <summary>该快照为什么为空（非空 = <see cref="SurfaceFieldEmptyReason.None"/>）。</summary>
    SurfaceFieldEmptyReason EmptyReason { get; }

    /// <summary>
    /// 快照派生的体积视图（<c>SurfaceVolumeTable</c> 的唯一输入；与 <see cref="Collect"/> 同源同版本）。
    /// <para>按 (NearDepthDip, FaceId, Order) 升序，调用方不再自行排序。</para>
    /// </summary>
    ReadOnlySpan<VolumeModel> Volumes { get; }

    /// <summary>
    /// 收集屏幕点沿视线由近到远的全部候选样本（含恒等元）。
    /// <para><paramref name="destination"/> 不足 ⇒ 返回所需数量（&gt; Length），调用方扩容重试；禁静默截断。</para>
    /// </summary>
    int Collect(float xDip, float yDip, Span<SurfaceOpticalSample> destination);

    /// <summary>单候选快路径：只取第一个覆盖该点的基底（公式与 <see cref="Collect"/> 相同）。</summary>
    bool TrySampleFirst(float xDip, float yDip, out SurfaceOpticalSample sample);
}
