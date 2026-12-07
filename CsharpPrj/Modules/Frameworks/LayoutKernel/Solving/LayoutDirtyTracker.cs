#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace Modules.Frameworks.LayoutKernel.Solving;

/// <summary>
/// 可选的节点 DPI 依赖声明：宿主比内核更清楚哪些平台度量/DIP 路径参与求解。
/// 未实现的模型保持历史行为（仅固定像素比较 DPI）；实现后由 <see cref="LayoutDirtyTracker{TNode}"/>
/// 在固定像素或 <see cref="IsDpiSensitive"/> 为 true 时比较实际 DPI。
/// </summary>
public interface ILayoutDpiSensitivity<TNode>
    where TNode : struct, IEquatable<TNode>
{
    bool IsDpiSensitive(TNode node);
}

/// <summary>
/// 脏块判定唯一真源。
/// <para>脏 = 无基准戳 ∨ 输入指纹变化 ∨ 父基准变化 ∨ 固定像素/显式 DPI 敏感组的 DPI 变化 ∨ 显式待算。</para>
/// <para>扩展 = 脏节点 → 其子孙（父尺寸变化向下传导）+ 同父兄弟组（行带最小宽重分配横向传导）；
/// 扩展后只保留本 scope 候选，跨 scope 零误伤。</para>
/// </summary>
public sealed class LayoutDirtyTracker<TNode>
    where TNode : struct, IEquatable<TNode>
{
    private readonly ILayoutModel<TNode> _model;
    private readonly ILayoutDpiSensitivity<TNode>? _dpiSensitivity;

    public LayoutDirtyTracker(ILayoutModel<TNode> model)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _dpiSensitivity = model as ILayoutDpiSensitivity<TNode>;
    }

    public LayoutDirtyBlock<TNode> Build(string scope)
    {
        var candidates = _model.CandidatesInScope(scope);
        if (candidates.Count == 0)
            return LayoutDirtyBlock<TNode>.Empty;

        var visited = new HashSet<TNode>();
        var stack = new Stack<TNode>();
        var inputHashes = new Dictionary<TNode, long>();

        foreach (var node in candidates)
        {
            if (_model.IsPending(node))
            {
                if (visited.Add(node))
                    stack.Push(node);
                continue;
            }

            // 基准不可解析 = 无法比对，按脏处理；指纹由输入快照携带，判定与写戳复用同一值（只算一次）。
            bool isDirty;
            if (!_model.TryGetInputs(node, out var inputs))
            {
                isDirty = true;
            }
            else
            {
                isDirty = InputsChanged(inputs, node);
                if (isDirty)
                    inputHashes[node] = inputs.InputHash;
            }

            if (isDirty && visited.Add(node))
                stack.Push(node);
        }

        if (stack.Count == 0)
            return LayoutDirtyBlock<TNode>.Empty;

        // 脏块扩展：子孙（纵向）+ 同父兄弟组（横向），穿透非候选的中间节点。
        while (stack.Count > 0)
        {
            var node = stack.Pop();

            foreach (var child in _model.ChildrenOf(node))
            {
                if (visited.Add(child))
                    stack.Push(child);
            }

            if (_model.TryGetParent(node, out var parent))
            {
                foreach (var sibling in _model.ChildrenOf(parent))
                {
                    if (visited.Add(sibling))
                        stack.Push(sibling);
                }
            }
        }

        var dirty = new List<TNode>();
        foreach (var node in candidates)
        {
            if (visited.Contains(node))
                dirty.Add(node);
        }

        if (dirty.Count == 0)
            return LayoutDirtyBlock<TNode>.Empty;

        var parents = new HashSet<TNode>();
        foreach (var node in dirty)
        {
            if (_model.ChildrenOf(node).Count > 0)
                parents.Add(node);
            if (_model.TryGetParent(node, out var parent))
                parents.Add(parent);
        }

        return new LayoutDirtyBlock<TNode>(scope, dirty, parents, inputHashes);
    }

    private bool InputsChanged(in LayoutInputs inputs, TNode node)
    {
        var stamp = inputs.Stamp;
        if (stamp.InputHash != inputs.InputHash)
            return true;

        var parent = inputs.ParentContentBox;
        if (stamp.ParentLeft != parent.X
            || stamp.ParentTop != parent.Y
            || stamp.ParentWidth != parent.Width
            || stamp.ParentHeight != parent.Height)
        {
            return true;
        }

        // 固定像素始终做 DIP→px；比例组仅在宿主声明确有 DIP/文本/Stack 依赖时比较。
        if (inputs.Constraints.IsFixedPixels)
            return stamp.DeviceDpi != inputs.DeviceDpi;

        return _dpiSensitivity?.IsDpiSensitive(node) == true
            && stamp.DeviceDpi != inputs.DeviceDpi;
    }
}
