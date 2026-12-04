namespace BasicMethod.GraphKernel;

/// <summary>通用有向边。Id 仅用于调用方标识/诊断，不参与图算法去重。</summary>
public sealed record GraphArc<TNode>(TNode From, TNode To, string? Id = null);

/// <summary>遍历预算与确定性策略。MaxNodes 含全部根节点。</summary>
public sealed record GraphWalkOptions(
    int MaxNodes,
    int MaxDepth,
    bool IncludeRoot = false,
    bool DetectCycles = true,
    bool SortNeighbors = false);

/// <summary>遍历结果。Nodes 按发现顺序排列；CycleNode 为重新进入当前路径的节点。</summary>
public sealed record GraphWalkResult<TNode>(
    IReadOnlyList<TNode> Nodes,
    bool IsTruncated,
    bool HasCycle,
    TNode? CycleNode);

/// <summary>Kahn 拓扑结果。Remaining 是排序后仍有入度的节点，可能包含环的下游，不宣称是精确环成员集合。</summary>
public sealed record TopologicalOrder<TNode>(
    IReadOnlyList<TNode> Ordered,
    IReadOnlyList<TNode> Remaining,
    bool HasCycle);
