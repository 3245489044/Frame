#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.LayoutKernel.Abstractions;

/// <summary>
/// 布局模型端口：内核只通过本接口读节点与输入快照，不接触 ECS/控件。
/// <para>实现方负责把组件/控件属性映射为值对象；映射必须无副作用（脏判定会重复调用）。</para>
/// </summary>
public interface ILayoutModel<TNode>
    where TNode : struct, IEquatable<TNode>
{
    /// <summary>scope 内的布局候选（比例 ∨ dock=Fill ∨ 固定像素）。</summary>
    IReadOnlyList<TNode> CandidatesInScope(string scope);

    /// <summary>直接子节点（含非候选，保证脏块沿树向下穿透中间节点）。</summary>
    IReadOnlyList<TNode> ChildrenOf(TNode parent);

    /// <summary>scope 内的分割容器。</summary>
    IReadOnlyList<TNode> SplittersInScope(string scope);

    bool TryGetInputs(TNode node, out LayoutInputs inputs);

    bool TryGetParent(TNode node, out TNode parent);

    /// <summary>是否有显式待算标记（结构变更等，无需比对基准戳）。</summary>
    bool IsPending(TNode node);

    /// <summary>声明输入指纹（比例/像素/分割比/意图/父节点/scope）。</summary>
    long ComputeInputHash(TNode node);
}

/// <summary>结算结果写回端口：写回必须幂等（值未变零写入）。</summary>
public interface ILayoutMutator<TNode>
    where TNode : struct, IEquatable<TNode>
{
    /// <summary>写结算结果 + 基准戳；返回是否实际变化。</summary>
    bool WriteComputed(TNode node, in LayoutBox box, in LayoutBasisStamp stamp);

    bool WriteAllocation(TNode node, in LayoutAllocation allocation);

    void ClearPending(TNode node);

    void MarkApplied(TNode node);

    /// <summary>清容器尺寸缓存，强制按新基准重算。</summary>
    void ClearContainerSize(TNode node);
}
