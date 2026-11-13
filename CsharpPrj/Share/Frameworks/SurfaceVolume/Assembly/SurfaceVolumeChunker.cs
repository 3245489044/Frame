using System;
using System.Collections.Generic;
using Share.SurfaceVolume.Model;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 无限深度切块（纯函数）：排序 → 以第 <c>ceiling</c> 个体积的远端为切点 → 跨切点体积拆段 → 生成可续请求序列。
/// <para><b>序</b>：直接调模型层 <see cref="SurfaceVolumeVisibility.CompareOrder"/>（Near 升序第一键，并列才按
/// <c>(round(z/q), OrderedRank)</c>），本层不另写比较规则；q 由调用方按位置量子单源给出，只参与并列。</para>
/// <para><b>不压平</b>：第 <c>ceiling+1</c> 个及以后的体积一律进入后续块，禁丢弃/合并；当一块内深度复杂度本身超过
/// <c>ceiling</c>（多个体积同深度起点）时，该块以超出上限的段数显式产出（<see cref="SurfaceVolumeChunkRequest.ExceedsCeiling"/>），
/// 而不是靠少放段凑上限（那才是静默截断）。</para>
/// <para>本层只产请求：<see cref="SurfaceVolumeChunkRequest.Entry"/> 表达「A 的出口 = B 的入口」，
/// 求值由引擎侧带累加态的入口完成（现有 <c>PenetrationKernel.Composite</c> 超 <c>MaxVolumesPerPixel</c>=16 直接抛
/// — <c>PenetrationKernel.cs:88-90</c>，不能承载跨块链；带累加态的新入口属引擎侧，此处只定义请求形态）。</para>
/// </summary>
public static class SurfaceVolumeChunker
{
    /// <summary>生成切块计划（非法输入 ⇒ 抛；计划保证程长守恒）。</summary>
    /// <param name="volumes">候选体积（无序；内部按模型层序规则排定）。</param>
    /// <param name="ceiling">每块段数上限（≥1，通常取内核 <c>MaxVolumesPerPixel</c>）。</param>
    /// <param name="depthQuantumDip">深度量化档 q（DIP，正有限）：只参与并列裁决，来源须为位置量子单源。</param>
    public static SurfaceVolumeChunkPlan Plan(
        IReadOnlyList<VolumeModel> volumes, int ceiling, float depthQuantumDip)
    {
        ArgumentNullException.ThrowIfNull(volumes);
        if (ceiling < 1)
            throw new ArgumentOutOfRangeException(nameof(ceiling), $"每块段数上限必须 ≥1（{ceiling}）");
        if (!(depthQuantumDip > 0f) || !float.IsFinite(depthQuantumDip))
            throw new ArgumentOutOfRangeException(
                nameof(depthQuantumDip), $"深度量化档必须为有限正数（{depthQuantumDip}）");

        var ordered = new VolumeModel[volumes.Count];
        var sourceOrder = new int[volumes.Count];
        for (var i = 0; i < volumes.Count; i++)
        {
            var volume = volumes[i];
            volume.Validate("SurfaceVolumeChunker.Plan");
            ordered[i] = volume;
            sourceOrder[i] = i;
        }

        Array.Sort(sourceOrder, (left, right) =>
        {
            var comparison = SurfaceVolumeVisibility.CompareOrder(ordered[left], ordered[right], depthQuantumDip);
            return comparison != 0 ? comparison : left.CompareTo(right);
        });

        var sorted = new VolumeModel[volumes.Count];
        var work = new List<WorkItem>(volumes.Count);
        for (var i = 0; i < sourceOrder.Length; i++)
        {
            sorted[i] = ordered[sourceOrder[i]];
            work.Add(new WorkItem(i, sorted[i]));
        }

        var requests = new List<SurfaceVolumeChunkRequest>();
        while (work.Count > 0)
        {
            var chunkStart = float.PositiveInfinity;
            for (var i = 0; i < work.Count; i++)
                chunkStart = MathF.Min(chunkStart, work[i].Volume.NearDepthDip);

            var cut = SelectCut(work, ceiling, chunkStart);
            if (!(cut > chunkStart))
                throw new InvalidOperationException(
                    $"SurfaceVolumeChunker.Plan: 切点未推进（start={chunkStart}, cut={cut}）");

            var segments = new List<SurfaceVolumeChunkSegment>(Math.Min(work.Count, ceiling));
            var remain = new List<WorkItem>(work.Count);
            for (var i = 0; i < work.Count; i++)
            {
                var item = work[i];
                var volume = item.Volume;
                if (volume.NearDepthDip >= cut)
                {
                    remain.Add(item);
                    continue;
                }

                var original = sorted[item.SourceIndex];
                segments.Add(new SurfaceVolumeChunkSegment
                {
                    SourceIndex = item.SourceIndex,
                    // 跨切点的体积只裁远端；程长守恒由 VerifyConservation 复核。
                    Volume = volume.FarDepthDip > cut ? volume with { FarDepthDip = cut } : volume,
                    IsHead = volume.NearDepthDip == original.NearDepthDip,
                    IsTail = volume.FarDepthDip <= cut,
                });

                if (volume.FarDepthDip > cut)
                    remain.Add(new WorkItem(item.SourceIndex, volume with { NearDepthDip = cut }));
            }

            requests.Add(new SurfaceVolumeChunkRequest
            {
                Index = requests.Count,
                EntryDepthDip = chunkStart,
                ExitDepthDip = cut,
                Segments = segments,
                Entry = requests.Count == 0
                    ? SurfaceVolumeAccumulatorFeed.Begin
                    : SurfaceVolumeAccumulatorFeed.After(requests.Count - 1),
                Ceiling = ceiling,
            });

            remain.Sort((left, right) =>
            {
                var comparison = SurfaceVolumeVisibility.CompareOrder(
                    left.Volume, right.Volume, depthQuantumDip);
                return comparison != 0 ? comparison : left.SourceIndex.CompareTo(right.SourceIndex);
            });
            work = remain;
        }

        var plan = new SurfaceVolumeChunkPlan
        {
            OrderedVolumes = sorted,
            Requests = requests,
            Ceiling = ceiling,
        };
        plan.VerifyConservation();
        return plan;
    }

    /// <summary>
    /// 选切点：能装下时取最大远端；否则取「第 ceiling 个的远端」与「未入选段的最小近端」的较小者
    /// （后者保证没有段在切点之前开始却被留在后面的块里 ⇒ 无空洞）。
    /// <para>未入选段与当前块同起点时任何深度切点都会留下空洞，此时改取同起点段的最小远端，
    /// 以超限段数显式成块（不丢任何体积）。</para>
    /// </summary>
    private static float SelectCut(List<WorkItem> work, int ceiling, float chunkStart)
    {
        if (work.Count <= ceiling)
        {
            var maxFar = float.NegativeInfinity;
            for (var i = 0; i < work.Count; i++)
                maxFar = MathF.Max(maxFar, work[i].Volume.FarDepthDip);

            return maxFar;
        }

        var farAtCeiling = work[ceiling - 1].Volume.FarDepthDip;
        var nextNear = float.PositiveInfinity;
        for (var i = ceiling; i < work.Count; i++)
            nextNear = MathF.Min(nextNear, work[i].Volume.NearDepthDip);

        if (nextNear > chunkStart)
            return MathF.Min(farAtCeiling, nextNear);

        var cut = float.PositiveInfinity;
        for (var i = 0; i < work.Count; i++)
            if (work[i].Volume.NearDepthDip == chunkStart)
                cut = MathF.Min(cut, work[i].Volume.FarDepthDip);

        return cut;
    }

    private readonly record struct WorkItem(int SourceIndex, VolumeModel Volume);
}
