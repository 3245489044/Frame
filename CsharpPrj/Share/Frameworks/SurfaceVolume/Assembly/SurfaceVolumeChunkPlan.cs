using System;
using System.Collections.Generic;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 无限深度切块计划：有序体积 + 可续请求序列。
/// <para><see cref="OrderedVolumes"/> 是分段下标的唯一索引域；<see cref="Requests"/> 的块按深度首尾相接。</para>
/// </summary>
public sealed record SurfaceVolumeChunkPlan
{
    /// <summary>按模型层序（<c>SurfaceVolumeVisibility.CompareOrder</c>）排定的体积（分块前的原始区间）。</summary>
    public IReadOnlyList<VolumeModel> OrderedVolumes { get; init; } = Array.Empty<VolumeModel>();

    /// <summary>可续请求序列（链首入口 = Identity，其余入口 = 前驱出口）。</summary>
    public IReadOnlyList<SurfaceVolumeChunkRequest> Requests { get; init; } = Array.Empty<SurfaceVolumeChunkRequest>();

    /// <summary>每块段数上限（内核每像素切点上限）。</summary>
    public int Ceiling { get; init; }

    /// <summary>段数超过上限的块数（&gt;0 = 深度复杂度超限的显式事实，不是丢弃）。</summary>
    public int OverflowRequestCount
    {
        get
        {
            var count = 0;
            for (var i = 0; i < Requests.Count; i++)
                if (Requests[i].ExceedsCeiling) count++;

            return count;
        }
    }

    /// <summary>
    /// 守恒校验：每源体积的总程长 = 原程长、首尾相接、无丢弃、无合并、无越界。
    /// <para>不成立 ⇒ 抛（判「静默截断」，不得降级为告警后继续）。</para>
    /// </summary>
    public void VerifyConservation()
    {
        const float toleranceDip = 1e-3f;

        if (OrderedVolumes.Count == 0)
        {
            if (Requests.Count != 0)
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker: 无体积却产出 {Requests.Count} 个请求");

            return;
        }

        if (Requests.Count == 0)
            throw new InvalidOperationException(
                $"SurfaceVolumeChunker: {OrderedVolumes.Count} 个体积未产出任何请求（丢弃）");

        var covered = new double[OrderedVolumes.Count];
        var segmentsPerSource = new int[OrderedVolumes.Count];
        var previousExit = float.NegativeInfinity;

        for (var index = 0; index < Requests.Count; index++)
        {
            var request = Requests[index];
            if (request.Index != index)
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker: 请求序断裂（期望 {index}, 实际 {request.Index}）");

            var expectedFeed = index == 0
                ? SurfaceVolumeAccumulatorFeed.Begin
                : SurfaceVolumeAccumulatorFeed.After(index - 1);
            if (request.Entry != expectedFeed)
                throw new InvalidOperationException($"SurfaceVolumeChunker: 请求 {index} 的累加态入口未接前驱出口");

            if (!(request.ExitDepthDip > request.EntryDepthDip))
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker: 请求 {index} 深度区间未推进（{request.EntryDepthDip}..{request.ExitDepthDip}）");

            if (request.EntryDepthDip < previousExit - toleranceDip)
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker: 请求 {index} 与上一块深度重叠（entry={request.EntryDepthDip}, prevExit={previousExit}）");

            previousExit = request.ExitDepthDip;

            if (request.Segments.Count == 0)
                throw new InvalidOperationException($"SurfaceVolumeChunker: 请求 {index} 为空块");

            for (var s = 0; s < request.Segments.Count; s++)
            {
                var segment = request.Segments[s];
                if ((uint)segment.SourceIndex >= (uint)OrderedVolumes.Count)
                    throw new InvalidOperationException(
                        $"SurfaceVolumeChunker: 请求 {index} 段 {s} 的源下标越界（{segment.SourceIndex}）");

                var length = segment.Volume.PathLengthDip;
                if (!(length > 0f) || !float.IsFinite(length))
                    throw new InvalidOperationException(
                        $"SurfaceVolumeChunker: 请求 {index} 段 {s} 程长非正（{length}）");

                if (segment.Volume.NearDepthDip < request.EntryDepthDip - toleranceDip
                    || segment.Volume.FarDepthDip > request.ExitDepthDip + toleranceDip)
                    throw new InvalidOperationException(
                        $"SurfaceVolumeChunker: 请求 {index} 段 {s} 越出块区间"
                        + $"（{segment.Volume.NearDepthDip}..{segment.Volume.FarDepthDip} ⊄ "
                        + $"{request.EntryDepthDip}..{request.ExitDepthDip}）");

                covered[segment.SourceIndex] += length;
                segmentsPerSource[segment.SourceIndex]++;
            }
        }

        double totalOriginal = 0;
        double totalCovered = 0;
        for (var i = 0; i < OrderedVolumes.Count; i++)
        {
            var original = OrderedVolumes[i];
            if (segmentsPerSource[i] == 0)
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker: 体积 {i}（rank={original.OrderedRank}）被丢弃");

            totalOriginal += original.PathLengthDip;
            totalCovered += covered[i];

            var delta = covered[i] - original.PathLengthDip;
            if (Math.Abs(delta) > toleranceDip)
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker: 体积 {i} 程长不守恒（原 {original.PathLengthDip}, 覆盖 {covered[i]}）");
        }

        if (Math.Abs(totalCovered - totalOriginal) > toleranceDip * OrderedVolumes.Count)
            throw new InvalidOperationException(
                $"SurfaceVolumeChunker: 总程长不守恒（原 {totalOriginal}, 覆盖 {totalCovered}）");
    }
}
