using System.Runtime.CompilerServices;
using GraphFoundation.Kernel;
using DataCenter.Protocol.Dataflow;
using DataCenter.Protocol.Generation;

namespace DataCenter.Core.Dataflow;

/// <summary>
/// 图查询面（D6：六问）—— 全部只读；影响面与重算计划同源（委托 <see cref="IRecomputePlanner"/>）。
/// 纪律：遇环返回 Skipped 不抛；预算到界显式 IsTruncated；无记录 ⇒ Undetermined（≠ 不存在）。
/// 权威: Frame\DataCenter\Doc\DataCenter-工作流数据产品图框架-设计与实施.md §6.1。
/// </summary>
public sealed class GraphQuery : IGraphQuery
{
    // 旧构造未显式给历史时，保留同 registry 新建查询面的共享语义；跨代 registry 由宿主显式传入实例历史。
    private static readonly ConditionalWeakTable<IGraphSchemaRegistry, GraphSnapshotHistory> Histories = new();
    private readonly GraphSnapshotHistory _history;
    private readonly IGraphSchemaRegistry _schema;
    private readonly IGraphStore _store;
    private readonly IProvenanceStore _provenance;
    private readonly IRecomputePlanner _planner;

    public GraphQuery(
        IGraphSchemaRegistry schema,
        IGraphStore store,
        IProvenanceStore provenance,
        IRecomputePlanner planner,
        IStateGeneration? generation = null,
        GraphSnapshotHistory? snapshotHistory = null)
    {
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _provenance = provenance ?? throw new ArgumentNullException(nameof(provenance));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _history = snapshotHistory ?? Histories.GetValue(schema, static _ => new GraphSnapshotHistory());

        if (generation is not null)
            RegisterSnapshot(generation.Generation, schema.Schema);
    }

    /// <summary>登记某代模式快照（跨代 diff 的唯一数据来源；未登记代际 ⇒ 显式不可比）。</summary>
    public void RegisterSnapshot(int generation, GraphSchemaSpec schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        _history.Register(generation, schema);
    }

    public SubgraphResult Subgraph(string? levelId = null, int maxDepth = 0)
    {
        if (maxDepth < 0) throw new ArgumentOutOfRangeException(nameof(maxDepth), maxDepth, "maxDepth 不得为负。");

        var depthBudget = maxDepth > 0 ? maxDepth : _schema.Schema.MaxDepth;
        if (depthBudget < 1)
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "模式 MaxDepth 必须为正。");

        var allProducts = _schema.Schema.Products
            .Where(product => levelId is null
                              || string.Equals(product.LevelId, levelId.Trim(), StringComparison.Ordinal))
            .Select(product => product.ProductId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        var edges = DataflowEdgeSet.Load(_schema.Schema, _provenance);
        var selectedSetForRoots = allProducts.ToHashSet(StringComparer.Ordinal);
        var internalEdges = edges
            .Where(edge => selectedSetForRoots.Contains(edge.FromProductId)
                           && selectedSetForRoots.Contains(edge.ToProductId))
            .ToArray();
        var topology = GraphTopologyKernel.Kahn(
            allProducts,
            DataflowEdgeSet.ToArcs(internalEdges),
            StringComparer.Ordinal,
            StringComparer.Ordinal,
            stableReadyOrder: true,
            sortInitialNodes: true);
        var productsWithIncoming = internalEdges
            .Select(edge => edge.ToProductId)
            .ToHashSet(StringComparer.Ordinal);
        var roots = topology.Ordered.Where(id => !productsWithIncoming.Contains(id))
            .Concat(topology.Remaining)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        var walk = GraphTraversal.BreadthFirst(
            allProducts,
            DataflowEdgeSet.ToArcs(internalEdges),
            roots,
            new GraphWalkOptions(
                _schema.Schema.MaxNodes,
                depthBudget,
                IncludeRoot: true,
                DetectCycles: true,
                SortNeighbors: true),
            StringComparer.Ordinal,
            StringComparer.Ordinal);

        var selectedSet = new HashSet<string>(walk.Nodes, StringComparer.Ordinal);
        var selectedEdges = internalEdges
            .Where(e => selectedSet.Contains(e.FromProductId) && selectedSet.Contains(e.ToProductId))
            .OrderBy(e => e.EdgeId, StringComparer.Ordinal)
            .ToArray();
        // Kahn 剩余节点全部补根：环本身及环下游不会因从源点不可达而静默消失。
        var hasCycle = topology.HasCycle;
        var status = hasCycle
            ? GraphQueryStatus.Skipped
            : walk.IsTruncated ? GraphQueryStatus.Truncated : GraphQueryStatus.Ok;
        var reason = hasCycle
            ? "cycle-detected"
            : walk.IsTruncated
                ? walk.Nodes.Count < _schema.Schema.MaxNodes ? "depth-limit-truncated" : "limit-truncated"
                : null;

        return new SubgraphResult(walk.Nodes.ToArray(), selectedEdges, walk.IsTruncated, status, reason);
    }

    public HierarchyWalkResult Ancestors(string productId) => Walk(productId, ancestors: true);

    public HierarchyWalkResult Descendants(string productId) => Walk(productId, ancestors: false);

    public ImpactResult Impact(string productIdOrFieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productIdOrFieldPath);

        var input = productIdOrFieldPath.Trim();
        var plan = _schema.TryGetProduct(input, out _)
            ? _planner.PlanFromProduct(input)
            : _planner.PlanFromField(input);

        return new ImpactResult(plan.Steps.Select(s => s.ProductId).ToArray(), plan.IsTruncated, plan.Status, plan.Reason);
    }

    public FieldLineageResult FieldLineage(string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);

        var target = fieldPath.Trim();
        var links = new List<FieldLineageLink>();
        var mismatchedEdges = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var edge in DataflowEdgeSet.Load(_schema.Schema, _provenance))
        {
            var targetTouchesEdge = DataflowEdgeSet.MatchesField(edge.FromFields, target)
                                    || DataflowEdgeSet.MatchesField(edge.ToFields, target);
            var pairs = GraphRules.PairFields(edge.FromFields, edge.ToFields, out var lengthMismatch);
            if (lengthMismatch && targetTouchesEdge) mismatchedEdges.Add(edge.EdgeId);

            foreach (var (from, to) in pairs)
            {
                if (!FieldPathMatcher.Matches(from, target) && !FieldPathMatcher.Matches(to, target))
                    continue;
                links.Add(new FieldLineageLink($"{edge.FromProductId}.{from}", $"{edge.ToProductId}.{to}", edge.EdgeId, edge.Assertion));
            }
        }

        var mismatchReason = mismatchedEdges.Count == 0
            ? null
            : $"field-pair-length-mismatch:{string.Join(",", mismatchedEdges)}";

        if (links.Count == 0)
        {
            return new FieldLineageResult(
                [],
                GraphQueryStatus.Undetermined,
                mismatchReason ?? $"field-lineage-undetermined:{target}");
        }

        return new FieldLineageResult(
            links.OrderBy(l => l.EdgeId, StringComparer.Ordinal).ThenBy(l => l.FromFieldPath, StringComparer.Ordinal).ToArray(),
            GraphQueryStatus.Ok,
            mismatchReason);
    }

    public GraphDiffResult Diff(int fromGeneration, int toGeneration)
    {
        _history.TryGet(fromGeneration, out var from);
        _history.TryGet(toGeneration, out var to);

        if (from is null || to is null)
        {
            return new GraphDiffResult(fromGeneration, toGeneration, [], [], [],
                GraphQueryStatus.Undetermined, "generation-snapshot-unavailable");
        }

        var fromProducts = from.Products.ToDictionary(p => p.ProductId, p => p, StringComparer.Ordinal);
        var toProducts = to.Products.ToDictionary(p => p.ProductId, p => p, StringComparer.Ordinal);

        var added = toProducts.Keys.Where(k => !fromProducts.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var removed = fromProducts.Keys.Where(k => !toProducts.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var changed = toProducts.Keys
            .Where(k => fromProducts.TryGetValue(k, out var previous)
                        && !GraphRules.ProductShapeEquals(previous, toProducts[k]))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        var fromEdges = from.DeclaredEdges.ToDictionary(edge => edge.EdgeId, StringComparer.Ordinal);
        var toEdges = to.DeclaredEdges.ToDictionary(edge => edge.EdgeId, StringComparer.Ordinal);
        added = added.Concat(toEdges.Keys.Where(id => !fromEdges.ContainsKey(id)).Select(id => "edge:" + id))
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        removed = removed.Concat(fromEdges.Keys.Where(id => !toEdges.ContainsKey(id)).Select(id => "edge:" + id))
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        changed.AddRange(toEdges.Keys
            .Where(fromEdges.ContainsKey)
            .Where(id => !GraphRules.EdgeShapeEquals(fromEdges[id], toEdges[id]))
            .Select(id => "edge:" + id));

        return new GraphDiffResult(
            fromGeneration,
            toGeneration,
            added,
            removed,
            changed.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            GraphQueryStatus.Ok);
    }

    public ProvenanceResult Provenance(string productId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);

        var records = _provenance.Get(productId.Trim());
        var latestBusinessRecord = records.LastOrDefault(
            record => !ProvenanceTappedQuery.IsQueryAudit(record, _provenance));
        return latestBusinessRecord is null
            ? new ProvenanceResult(productId.Trim(), null, GraphQueryStatus.Undetermined, "provenance-not-recorded")
            : new ProvenanceResult(productId.Trim(), latestBusinessRecord, GraphQueryStatus.Ok);
    }

    /// <summary>归属遍历（structure.owns：From = 父 / 前驱，To = 子 / 后继）；遇环 ⇒ Skipped，预算到界 ⇒ Truncated。</summary>
    private HierarchyWalkResult Walk(string productId, bool ancestors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);

        var start = productId.Trim();
        var options = new GraphWalkOptions(
            _schema.Schema.MaxNodes,
            _schema.Schema.MaxDepth,
            IncludeRoot: false,
            DetectCycles: true,
            SortNeighbors: true);

        var arcs = _store.Declarations(DataEdgeKinds.StructureOwns)
            .Select(declaration => new GraphArc<string>(
                ancestors ? declaration.ToId : declaration.FromId,
                ancestors ? declaration.FromId : declaration.ToId))
            .ToArray();
        var nodes = arcs.SelectMany(arc => new[] { arc.From, arc.To }).Append(start).Distinct(StringComparer.Ordinal);
        var walk = GraphTraversal.DepthFirst(
            nodes, arcs, [start], options, StringComparer.Ordinal, StringComparer.Ordinal);

        if (walk.HasCycle)
            return new HierarchyWalkResult(walk.Nodes, walk.IsTruncated, GraphQueryStatus.Skipped, "cycle-detected");

        return walk.IsTruncated
            ? new HierarchyWalkResult(walk.Nodes, true, GraphQueryStatus.Truncated, "limit-truncated")
            : new HierarchyWalkResult(walk.Nodes, false, GraphQueryStatus.Ok);
    }

}
