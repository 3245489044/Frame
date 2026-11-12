#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.LayoutKernel.Solving;

/// <summary>脏块：一次重排实际需要触及的节点集合 + 需要重算兄弟分配的父集合。</summary>
public sealed class LayoutDirtyBlock<TNode>
    where TNode : struct, IEquatable<TNode>
{
    public static readonly LayoutDirtyBlock<TNode> Empty =
        new(string.Empty, Array.Empty<TNode>(), new HashSet<TNode>(), null);

    public LayoutDirtyBlock(
        string scope,
        IReadOnlyList<TNode> entities,
        HashSet<TNode> parents,
        IReadOnlyDictionary<TNode, long>? inputHashes = null)
    {
        Scope = scope;
        Entities = entities;
        Parents = parents;
        InputHashes = inputHashes;
    }

    public string Scope { get; }

    /// <summary>脏块内的布局候选（索引枚举序；父先子后由收敛循环保证）。</summary>
    public IReadOnlyList<TNode> Entities { get; }

    /// <summary>需要重算「比例 + 最小像素」分配的父节点集合（只含脏块相关父）。</summary>
    public HashSet<TNode> Parents { get; }

    /// <summary>
    /// 判定期已算出的声明输入指纹，供结算成功时直接写基准戳，
    /// 避免在写戳时对同一节点二次计算（判据与写入共用同一来源）。
    /// </summary>
    public IReadOnlyDictionary<TNode, long>? InputHashes { get; }

    public bool IsEmpty => Entities.Count == 0;
}
