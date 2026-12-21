using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Node.Frame;

/// <summary>
/// 帧级**轮内到达序**分配（通用；域无关）：按 <c>(Round, Seq)</c> 稳定排序后，每轮 ordinal 从 1 连续递增。
/// <para>
/// 调用方须在过滤/塑形**之前**对整批帧调用本方法：被跳过/未呈现的帧仍消耗 ordinal（后续帧身份不前移）。
/// 同一算法服务所有帧族，禁止各适配器自维护 round-rank 表或用容器级 <c>Seq</c> 冒充轮内序。
/// </para>
/// </summary>
public static class FrameOrdinalOrder
{
    /// <summary>为帧记录批分配轮内序；返回数组与入参索引对齐。</summary>
    /// <param name="frames">整批帧记录（顺序任意）。</param>
    public static long[] Allocate(IReadOnlyList<FrameRecord> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        return Allocate(frames, static frame => frame.Round, static frame => frame.Seq);
    }

    /// <summary>为任意批分配轮内序（同 <c>Round</c> 内按 <c>Seq</c>，再按输入序稳定裁决）。</summary>
    /// <param name="frames">整批帧。</param>
    /// <param name="roundOf">取轮次。</param>
    /// <param name="seqOf">取容器级到达序。</param>
    public static long[] Allocate<T>(
        IReadOnlyList<T> frames, Func<T, int> roundOf, Func<T, long> seqOf)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(roundOf);
        ArgumentNullException.ThrowIfNull(seqOf);

        var ordinals = new long[frames.Count];
        if (frames.Count == 0) return ordinals;

        var order = Enumerable.Range(0, frames.Count)
            .OrderBy(index => roundOf(frames[index]))
            .ThenBy(index => seqOf(frames[index]))
            .ThenBy(index => index)
            .ToArray();

        var nextByRound = new Dictionary<int, long>();
        foreach (var index in order)
        {
            var round = roundOf(frames[index]);
            nextByRound.TryGetValue(round, out var current);
            current++;
            nextByRound[round] = current;
            ordinals[index] = current;
        }

        return ordinals;
    }
}
