using System;
using System.Collections.Generic;
using System.Numerics;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 一次合并绘制：同一渲染单元页内的一段连续索引区间。
/// <para><see cref="InstanceCount"/> 是被收敛进来的数据块数——
/// <c>DrawRatio = 绘制数 / DrawnChunkCount</c> 的分母来自真实块数，不由本类型推断。</para>
/// </summary>
public readonly record struct MeshDrawRange(
    MeshGroupKey Group,
    int IndexOffset,
    int IndexCount,
    int InstanceCount,
    Matrix4x4 World);

/// <summary>
/// 批次编码器（<see cref="IMeshBatchEncoder"/> 实现）：按 <see cref="MeshGroupKey"/> 聚合、
/// 按页内索引连续性收敛绘制次数。
/// <para><b>收敛条件</b>：同组 + 索引区间首尾相接 + 世界矩阵一致。三者同时成立才合并，
/// 因此「同组但中间夹着未通过剔除的块」不会被并进来——剔除语义逐块保留。</para>
/// <para><b>Pass 顺序</b>：本类型不重排 pass。录制顺序由宿主的 pass 注册表决定（注册序即
/// <see cref="PassKey.SortKey"/> 序），每个 pass 在 <see cref="BeginPass"/>/<see cref="EndPass"/>
/// 之间完成编码与录制；跨 pass 重排会破坏状态绑定，因此不提供。</para>
/// </summary>
public sealed class MeshBatchEncoder : IMeshBatchEncoder
{
    private readonly List<MeshInstance> _instances = new();
    private readonly List<MeshDrawRange> _draws = new();
    private bool _open;
    private PassKey _pass;
    private int _shaderId;

    /// <summary>当前（或最近一次）编码的 pass。</summary>
    public PassKey CurrentPass => _pass;

    /// <summary>当前 pass 的着色器标识（宿主自定义，编码器只透传）。</summary>
    public int ShaderId => _shaderId;

    /// <summary>最近一次 <see cref="EndPass"/> 产出的绘制区间；下一次 <see cref="BeginPass"/> 前有效。</summary>
    public IReadOnlyList<MeshDrawRange> Draws => _draws;

    /// <summary>最近一次 <see cref="EndPass"/> 收敛掉的实例数（= 被合并的数据块数）。</summary>
    public int MergedInstanceCount { get; private set; }

    public void BeginPass(in PassKey pass, int shaderId)
    {
        if (_open)
            throw new InvalidOperationException(
                $"pass '{_pass.Name}' 尚未 EndPass，不能开始 '{pass.Name}'");

        _open = true;
        _pass = pass;
        _shaderId = shaderId;
        _instances.Clear();
        _draws.Clear();
        MergedInstanceCount = 0;
    }

    public void Add(in MeshInstance instance)
    {
        if (!_open)
            throw new InvalidOperationException("Add 必须先 BeginPass");
        if (instance.Slice.IsEmpty)
            return;

        _instances.Add(instance);
    }

    public int EndPass()
    {
        if (!_open)
            throw new InvalidOperationException("EndPass 之前没有 BeginPass");

        _open = false;
        BuildDraws();
        return _draws.Count;
    }

    private void BuildDraws()
    {
        if (_instances.Count == 0)
            return;

        _instances.Sort(static (a, b) => Compare(a, b));

        var first = _instances[0];
        var current = new MeshDrawRange(
            first.Group, first.Slice.IndexOffset, first.Slice.IndexCount, 1, first.World);

        for (int i = 1; i < _instances.Count; i++)
        {
            var instance = _instances[i];
            bool sameGroup = instance.Group == current.Group;
            bool contiguous = instance.Slice.IndexOffset == current.IndexOffset + current.IndexCount;
            bool sameWorld = instance.World == current.World;

            if (sameGroup && contiguous && sameWorld)
            {
                current = current with
                {
                    IndexCount = current.IndexCount + instance.Slice.IndexCount,
                    InstanceCount = current.InstanceCount + 1
                };
                continue;
            }

            _draws.Add(current);
            current = new MeshDrawRange(
                instance.Group, instance.Slice.IndexOffset, instance.Slice.IndexCount, 1, instance.World);
        }

        _draws.Add(current);
        MergedInstanceCount = _instances.Count;
    }

    /// <summary>排序键：渲染单元 → 页内索引偏移。页内偏移升序保证连续区间只差一次累加。</summary>
    private static int Compare(in MeshInstance a, in MeshInstance b)
    {
        int byGroup = CompareGroup(a.Group, b.Group);
        return byGroup != 0 ? byGroup : a.Slice.IndexOffset.CompareTo(b.Slice.IndexOffset);
    }

    private static int CompareGroup(in MeshGroupKey a, in MeshGroupKey b)
    {
        int byX = a.X.CompareTo(b.X);
        if (byX != 0)
            return byX;
        int byY = a.Y.CompareTo(b.Y);
        return byY != 0 ? byY : a.Z.CompareTo(b.Z);
    }
}
