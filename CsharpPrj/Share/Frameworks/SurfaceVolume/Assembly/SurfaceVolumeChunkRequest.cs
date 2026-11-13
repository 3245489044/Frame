using System;
using System.Collections.Generic;
using Share.SurfaceVolume.Model;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 跨块的累加态（前到后累积的中途值）：颜色 + 透射率 + 折射偏移。
/// <para>值只由引擎侧求值产生；本层只承载与传递，不做任何混合/衰减运算。</para>
/// </summary>
public readonly record struct SurfaceVolumeAccumulator
{
    /// <summary>已累积的前景辐射度（线性光）。</summary>
    public SurfaceVolumeTint Color { get; init; }

    /// <summary>剩余透射率。</summary>
    public float Transmittance { get; init; }

    /// <summary>累积折射屏移（DIP）。</summary>
    public float RefractionOffsetDip { get; init; }

    /// <summary>恒等态（起点：无前景、全透、无位移）。</summary>
    public static SurfaceVolumeAccumulator Identity
        => new() { Color = SurfaceVolumeTint.Black, Transmittance = 1f, RefractionOffsetDip = 0f };
}

/// <summary>
/// 累加态的入口来源：表达「请求 A 的出口作为请求 B 的入口」。
/// <para>引擎侧带累加态的入口应实现为 <c>CompositeAccumulate(entry, segments) → exit</c>，
/// 调用方按本链接把 <c>exit(A)</c> 传给 <c>entry(B)</c>；现有 <c>PenetrationKernel.Composite</c>
/// 超 16 直接抛，不能承载跨块链（新增入口属引擎侧，不在本层实现）。</para>
/// </summary>
public readonly record struct SurfaceVolumeAccumulatorFeed
{
    // 内部存「下标+1」：使 default 结构体即为链首（避免缺省值被误读成 After(0)）。
    private readonly int _encoded;

    private SurfaceVolumeAccumulatorFeed(int encoded) => _encoded = encoded;

    /// <summary>前驱请求下标（&lt;0 = 链首）。</summary>
    public int PredecessorRequestIndex => _encoded - 1;

    /// <summary>链首：入口为 <see cref="SurfaceVolumeAccumulator.Identity"/>。</summary>
    public static SurfaceVolumeAccumulatorFeed Begin => default;

    /// <summary>是否链首。</summary>
    public bool IsBegin => _encoded <= 0;

    /// <summary>入口 = 指定请求的出口。</summary>
    /// <param name="requestIndex">前驱请求下标（非负）。</param>
    public static SurfaceVolumeAccumulatorFeed After(int requestIndex)
    {
        if (requestIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(requestIndex), $"前驱请求下标不得为负（{requestIndex}）");

        return new SurfaceVolumeAccumulatorFeed(requestIndex + 1);
    }
}

/// <summary>
/// 一块内的体积段：<see cref="SourceIndex"/> 指回输入体积，禁止合并（一块一源可多段）。
/// <para>与模型层的 <c>SurfaceVolumeSegment</c>（像素内的共程切段结果）是两个不同事实：本类型是**请求切块**的段。</para>
/// </summary>
public readonly record struct SurfaceVolumeChunkSegment
{
    /// <summary>源体积下标（<see cref="SurfaceVolumeChunkPlan.OrderedVolumes"/> 中的位置）。</summary>
    public int SourceIndex { get; init; }

    /// <summary>本段的体积（近/远端已按切点调整；其余字段与源体积一致）。</summary>
    public VolumeModel Volume { get; init; }

    /// <summary>是否含源体积的近端（false = 被上一块切开的续段）。</summary>
    public bool IsHead { get; init; }

    /// <summary>是否含源体积的远端（false = 在本块切点处续到下一块）。</summary>
    public bool IsTail { get; init; }
}

/// <summary>
/// 一次求值请求：一块体积段 + 入口累加态 + 深度区间。
/// <para>一块的段数上限 = <see cref="Ceiling"/>（内核切点上限）；超过属「深度复杂度超过上限」的显式事实，
/// 不是丢弃（<see cref="ExceedsCeiling"/> 可见，禁止靠少放段来凑上限）。</para>
/// </summary>
public sealed record SurfaceVolumeChunkRequest
{
    /// <summary>块序（从 0 递增）。</summary>
    public int Index { get; init; }

    /// <summary>本块覆盖的起始深度（DIP）；链首 = 最小近端深度。</summary>
    public float EntryDepthDip { get; init; }

    /// <summary>本块切点深度（DIP）；最后一块 = 最大远端深度。</summary>
    public float ExitDepthDip { get; init; }

    /// <summary>本块体积段（顺序无关：求值方按近端自行切段）。</summary>
    public IReadOnlyList<SurfaceVolumeChunkSegment> Segments { get; init; } = Array.Empty<SurfaceVolumeChunkSegment>();

    /// <summary>入口累加态来源（链首 = Identity，其余 = 前驱出口）。</summary>
    public SurfaceVolumeAccumulatorFeed Entry { get; init; } = SurfaceVolumeAccumulatorFeed.Begin;

    /// <summary>本块允许的段数上限（内核每像素切点上限）。</summary>
    public int Ceiling { get; init; }

    /// <summary>本块段数是否超过上限（超限只能显式记录，不得少放）。</summary>
    public bool ExceedsCeiling => Segments.Count > Ceiling;

    /// <summary>超限段数（未超限 = 0）。</summary>
    public int OverflowCount => Math.Max(0, Segments.Count - Ceiling);
}
