using System;
using System.Numerics;

namespace Modules.Hardware.Graphics;

/// <summary>格坐标（不绑定任何空间/体素类型，避免 Frame→Plate 的反向依赖）。</summary>
public readonly record struct GridCell(long X, long Y, long Z);

/// <summary>共享页内的一段连续区间（顶点/索引各一段）。</summary>
public readonly record struct MeshSlice(int VertexOffset, int VertexCount, int IndexOffset, int IndexCount)
{
    public bool IsEmpty => VertexCount == 0 || IndexCount == 0;
}

/// <summary>渲染单元键：数据块按策略折叠后的绘制单位。</summary>
public readonly record struct MeshGroupKey(long X, long Y, long Z);

/// <summary>渲染批次键（pass 身份 + 排序权重）。</summary>
public readonly record struct PassKey(string Name, int SortKey);

/// <summary>一个待绘制的渲染单元实例。</summary>
public readonly record struct MeshInstance(MeshGroupKey Group, MeshSlice Slice, Matrix4x4 World);

/// <summary>
/// 共享几何页：同一 pass 内的渲染单元在一页内连续分配，合并提交时按连续区间收敛绘制次数。
/// </summary>
public interface IMeshArena
{
    MeshSlice Alloc(int vertexCount, int indexCount);

    void Write(in MeshSlice slice, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices);

    void Free(in MeshSlice slice);
}

/// <summary>
/// 批次编码：渲染器不再逐块 <c>DrawIndexed</c>，而是把渲染单元交给编码器合并。
/// </summary>
public interface IMeshBatchEncoder
{
    void BeginPass(in PassKey pass, int shaderId);

    void Add(in MeshInstance instance);

    /// <summary>结束 pass：按页内连续性产出最少数量的绘制命令；返回本次发出的绘制数。</summary>
    int EndPass();
}

/// <summary>
/// 渲染单元策略：数据块（如 16 cm）与渲染单元（如 4×4×4 合并）解耦。
/// <para>只做分组事实，不做预算推断；档位由宿主按硬件档位选择。</para>
/// </summary>
public interface IMeshGroupPolicy
{
    /// <summary>每轴合并的数据块数（1/2/4）。</summary>
    int GroupExtent { get; }

    MeshGroupKey GroupOf(in GridCell chunk);
}
