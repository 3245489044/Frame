using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 整数分块策略：把数据块坐标按 <see cref="GroupExtent"/> 折叠为渲染单元键。
/// <para>只做分组事实（含负坐标的正确向下取整），不做预算推断；
/// 1024 个数据块在 extent=2 时最多 128 个渲染单元、extent=4 时最多 16 个（按体积计）。</para>
/// </summary>
public sealed class ChunkGroupMeshPolicy : IMeshGroupPolicy
{
    public ChunkGroupMeshPolicy(int groupExtent)
    {
        if (groupExtent is not (1 or 2 or 4))
            throw new ArgumentOutOfRangeException(nameof(groupExtent), "合并边长只允许 1/2/4");

        GroupExtent = groupExtent;
    }

    public int GroupExtent { get; }

    public MeshGroupKey GroupOf(in GridCell chunk) => new(
        FloorDiv(chunk.X, GroupExtent),
        FloorDiv(chunk.Y, GroupExtent),
        FloorDiv(chunk.Z, GroupExtent));

    /// <summary>统计给定数据块集合折叠后的渲染单元数（诊断/预算核算用）。</summary>
    public int CountGroups(ReadOnlySpan<GridCell> chunks)
    {
        if (chunks.IsEmpty)
            return 0;

        var groups = new HashSet<MeshGroupKey>();
        foreach (var chunk in chunks)
            groups.Add(GroupOf(chunk));
        return groups.Count;
    }

    private static long FloorDiv(long value, int divisor)
        => value >= 0 ? value / divisor : -((-value + divisor - 1) / divisor);
}

/// <summary>
/// 批次预算事实：数据块数与渲染单元数之比。
/// <para>比例由实测/推导的计数给出，不由本类型猜测；判据可复算：
/// <c>DrawRatio = Groups / DataChunks</c>，目标 ≤ 1/8 即"每 8 个数据块最多 1 次绘制"。</para>
/// </summary>
public readonly record struct MeshBatchBudget(long DataChunks, long Groups)
{
    public double DrawRatio => DataChunks > 0 ? (double)Groups / DataChunks : 0d;

    public bool MeetsTarget(double targetRatio) => DataChunks <= 0 || DrawRatio <= targetRatio;

    public static MeshBatchBudget Measure(IMeshGroupPolicy policy, ReadOnlySpan<GridCell> chunks)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (chunks.IsEmpty)
            return new MeshBatchBudget(0, 0);

        var groups = new HashSet<MeshGroupKey>();
        foreach (var chunk in chunks)
            groups.Add(policy.GroupOf(chunk));

        return new MeshBatchBudget(chunks.Length, groups.Count);
    }
}
