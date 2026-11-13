#nullable enable

using Share.SurfaceVolume.Assembly;
using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 帧源端口（装配侧实现）：按**内容代次**提供体积表与光学参数，供编排层判「本代是否可复用上一帧结果」。
/// <para>代次推进条件：卡集合/几何/声明、视口尺寸、深度量化档、光学参数任一变化；同代内两次读取必须同值。</para>
/// <para>实现纪律：表在发布后不可变（同代同一实例）；读取发生在渲染线程，不得阻塞或每次分配。</para>
/// </summary>
public interface ISurfaceEvalFrameSource
{
    /// <summary>当前内容代次（单调递增；任何相关内容变化即推进，禁回退/复用旧值）。</summary>
    long Generation { get; }

    /// <summary>
    /// 取该代次的体积表；null = 本代**不走体积路径**（调用方走既有整窗合成），不得当作空表处理。
    /// </summary>
    /// <param name="generation">内容代次（须为调用时刻的 <see cref="Generation"/>；旧代次 ⇒ 抛）。</param>
    SurfaceVolumeTable? TableOf(long generation);

    /// <summary>取该代次的光学参数（同代同一值；无声明时返回 <see cref="SurfaceEvalParameters.Default"/>）。</summary>
    /// <param name="generation">内容代次（须为调用时刻的 <see cref="Generation"/>；旧代次 ⇒ 抛）。</param>
    SurfaceEvalParameters ParametersOf(long generation);

    /// <summary>
    /// 取该代次的受保护区域（继承卡矩形）：与任一区域相交的 D≥2 tile 不得覆写，否则继承面被抹掉。
    /// <para>同 <see cref="TableOf"/> 契约：旧代次 ⇒ 抛；返回内存发布后不可变、不分配。</para>
    /// </summary>
    /// <param name="generation">内容代次（须为调用时刻的 <see cref="Generation"/>；旧代次 ⇒ 抛）。</param>
    ReadOnlySpan<SurfaceVolumeProtectedRegion> ProtectedRegionsOf(long generation);
}
