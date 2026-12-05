using System.Security.Cryptography;
using System.Text;
using GraphFoundation.Kernel;
using DataCenter.Protocol.Dataflow;

namespace DataCenter.Core.Dataflow;

/// <summary>
/// 受影响面重算规划器（D5）—— 纯函数：同输入同输出，可整体关闭回归「整链重跑」。
/// 闭包 = 起点 descendants（沿 data.* 边）∩ 预算（MaxNodes/MaxDepth）；序 = 拓扑序（Kahn，成环显式 Skipped）；
/// 到界 ⇒ IsTruncated 显式可见。
/// 权威: Frame\DataCenter\Doc\DataCenter-工作流数据产品图框架-设计与实施.md §3.5 / DP6。
/// </summary>
public sealed class RecomputePlanner : IRecomputePlanner
{
    private readonly IGraphSchemaRegistry _schema;
    private readonly IProvenanceStore _provenance;

    public RecomputePlanner(IGraphSchemaRegistry schema, IProvenanceStore provenance)
    {
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _provenance = provenance ?? throw new ArgumentNullException(nameof(provenance));
    }

    public RecomputePlan PlanFromProduct(string productId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);

        var root = productId.Trim();
        if (!_schema.TryGetProduct(root, out _))
            return new RecomputePlan([], false, GraphQueryStatus.Undetermined, $"product-not-registered:{root}");

        var edges = DataflowEdgeSet.Load(_schema.Schema, _provenance);
        return BuildPlan([root], edges);
    }

    public RecomputePlan PlanFromField(string fieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);

        var target = fieldPath.Trim();
        var edges = DataflowEdgeSet.Load(_schema.Schema, _provenance);
        var roots = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var edge in edges)
        {
            // 同一路径可能同时出现在两端；按“字段所属端点”选根，不能一律取 From。
            if (DataflowEdgeSet.MatchesField(edge.FromFields, target))
                roots.Add(edge.FromProductId);
            if (DataflowEdgeSet.MatchesField(edge.ToFields, target))
                roots.Add(edge.ToProductId);
        }

        // 孤立但已登记的 In/Out 字段也是合法重算起点，不能误报未登记。
        foreach (var product in _schema.Schema.Products)
        {
            if (DataflowEdgeSet.MatchesField(product.InFields.Select(field => field.Name), target)
                || DataflowEdgeSet.MatchesField(product.OutFields.Select(field => field.Name), target))
                roots.Add(product.ProductId);
        }

        if (roots.Count == 0)
            return new RecomputePlan([], false, GraphQueryStatus.Undetermined, $"field-not-registered:{target}");

        return BuildPlan(roots.ToArray(), edges);
    }

    public string ComputeIdempotencyKey(DataProductSpec product)
    {
        ArgumentNullException.ThrowIfNull(product);

        var inFields = string.Join(";", product.InFields
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => $"{f.Name}:{f.Type}:{(f.Required ? "1" : "0")}"));
        var payload = $"{product.ProductId}|{product.LevelId}|{inFields}";

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private RecomputePlan BuildPlan(IReadOnlyList<string> roots, IReadOnlyList<DataDependencyEdge> edges)
    {
        var registeredNodes = _schema.Schema.Products.Select(product => product.ProductId)
            .Concat(edges.SelectMany(edge => new[] { edge.FromProductId, edge.ToProductId }))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var walk = GraphTraversal.BreadthFirst(
            registeredNodes,
            DataflowEdgeSet.ToArcs(edges),
            roots,
            new GraphWalkOptions(
                _schema.Schema.MaxNodes,
                _schema.Schema.MaxDepth,
                IncludeRoot: true,
                DetectCycles: false,
                SortNeighbors: true),
            StringComparer.Ordinal,
            StringComparer.Ordinal);

        var nodes = walk.Nodes.ToArray();
        var topology = GraphTopologyKernel.Kahn(
            nodes,
            DataflowEdgeSet.ToArcs(edges),
            StringComparer.Ordinal,
            StringComparer.Ordinal,
            stableReadyOrder: true,
            sortInitialNodes: true);

        var steps = topology.Ordered.Select((id, index) => new RecomputeStep(id, index)).ToArray();
        var status = topology.HasCycle
            ? GraphQueryStatus.Skipped
            : walk.IsTruncated ? GraphQueryStatus.Truncated : GraphQueryStatus.Ok;
        var reason = topology.HasCycle ? "cycle-detected" : walk.IsTruncated ? "limit-truncated" : null;

        return new RecomputePlan(steps, walk.IsTruncated, status, reason);
    }

}
