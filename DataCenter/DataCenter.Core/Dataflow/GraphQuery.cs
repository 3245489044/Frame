using BasicMethod.GraphKernel;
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
    private readonly object _gate = new();
    private readonly Dictionary<int, GraphSchemaSpec> _snapshots = new();
    private readonly IGraphSchemaRegistry _schema;
    private readonly IGraphStore _store;
    private readonly IProvenanceStore _provenance;
    private readonly IRecomputePlanner _planner;

    public GraphQuery(
        IGraphSchemaRegistry schema,
        IGraphStore store,
        IProvenanceStore provenance,
        IRecomputePlanner planner,
        IStateGeneration? generation = null)
    {
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _provenance = provenance ?? throw new ArgumentNullException(nameof(provenance));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));

        if (generation is not null)
            _snapshots[generation.Generation] = schema.Schema;
    }

    /// <summary>登记某代模式快照（跨代 diff 的唯一数据来源；未登记代际 ⇒ 显式不可比）。</summary>
    public void RegisterSnapshot(int generation, GraphSchemaSpec schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        lock (_gate) _snapshots[generation] = schema;
    }

    public SubgraphResult Subgraph(string? levelId = null, int maxDepth = 0)
    {
        var depthBudget = maxDepth > 0 ? maxDepth : _schema.Schema.MaxDepth;
        var nodes = _schema.Schema.Products
            .Where(p => levelId is null || string.Equals(p.LevelId, levelId, StringComparison.Ordinal))
            .OrderBy(p => p.ProductId, StringComparer.Ordinal)
            .ToArray();

        var limit = _schema.Schema.MaxNodes;
        var truncated = nodes.Length > limit || depthBudget < 1;
        var selected = nodes.Take(limit).Select(p => p.ProductId).ToArray();
        var selectedSet = new HashSet<string>(selected, StringComparer.Ordinal);

        var edges = DataflowEdgeSet.Load(_schema.Schema, _provenance)
            .Where(e => selectedSet.Contains(e.FromProductId) && selectedSet.Contains(e.ToProductId))
            .ToArray();

        var status = truncated ? GraphQueryStatus.Truncated : GraphQueryStatus.Ok;
        return new SubgraphResult(selected, edges, truncated, status, truncated ? "limit-truncated" : null);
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

        foreach (var edge in DataflowEdgeSet.Load(_schema.Schema, _provenance))
        {
            foreach (var from in edge.FromFields)
            {
                foreach (var to in edge.ToFields)
                {
                    if (!FieldPathMatcher.Matches(from, target) && !FieldPathMatcher.Matches(to, target))
                        continue;
                    links.Add(new FieldLineageLink($"{edge.FromProductId}.{from}", $"{edge.ToProductId}.{to}", edge.EdgeId, edge.Assertion));
                }
            }
        }

        if (links.Count == 0)
            return new FieldLineageResult([], GraphQueryStatus.Undetermined, $"field-lineage-undetermined:{target}");

        return new FieldLineageResult(
            links.OrderBy(l => l.EdgeId, StringComparer.Ordinal).ThenBy(l => l.FromFieldPath, StringComparer.Ordinal).ToArray(),
            GraphQueryStatus.Ok);
    }

    public GraphDiffResult Diff(int fromGeneration, int toGeneration)
    {
        GraphSchemaSpec? from, to;
        lock (_gate)
        {
            _snapshots.TryGetValue(fromGeneration, out from);
            _snapshots.TryGetValue(toGeneration, out to);
        }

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
            .Where(k => fromProducts.TryGetValue(k, out var previous) && previous.Version != toProducts[k].Version)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        return new GraphDiffResult(fromGeneration, toGeneration, added, removed, changed, GraphQueryStatus.Ok);
    }

    public ProvenanceResult Provenance(string productId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);

        var records = _provenance.Get(productId.Trim());
        return records.Count == 0
            ? new ProvenanceResult(productId.Trim(), null, GraphQueryStatus.Undetermined, "provenance-not-recorded")
            : new ProvenanceResult(productId.Trim(), records[^1], GraphQueryStatus.Ok);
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
