using BasicMethod.GraphKernel;
using DataCenter.Protocol.Dataflow;

namespace DataCenter.Core.Dataflow;

/// <summary>
/// 数据流边的唯一读视图：声明边 → 观测边按 EdgeId 覆盖，仅保留 data.derives / data.aggregates。
/// 每次调用实时读取 provenance，不缓存跨调用快照。
/// </summary>
internal static class DataflowEdgeSet
{
    public static IReadOnlyList<DataDependencyEdge> Load(
        GraphSchemaSpec schema,
        IProvenanceStore provenance)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(provenance);

        var merged = new Dictionary<string, DataDependencyEdge>(StringComparer.Ordinal);
        foreach (var edge in schema.DeclaredEdges)
        {
            if (IsDataEdge(edge.EdgeKind))
                merged[edge.EdgeId] = edge;
        }

        foreach (var edge in provenance.ObservedEdges())
        {
            if (IsDataEdge(edge.EdgeKind))
                merged[edge.EdgeId] = edge;
        }

        return merged.Values.OrderBy(edge => edge.EdgeId, StringComparer.Ordinal).ToArray();
    }

    public static bool IsDataEdge(string kind)
        => string.Equals(kind, DataEdgeKinds.Derives, StringComparison.Ordinal)
           || string.Equals(kind, DataEdgeKinds.Aggregates, StringComparison.Ordinal);

    public static bool MatchesField(IEnumerable<string> fields, string target)
        => fields.Any(field => FieldPathMatcher.Matches(field, target));

    public static IEnumerable<GraphArc<string>> ToArcs(IEnumerable<DataDependencyEdge> edges)
        => edges.Select(edge => new GraphArc<string>(edge.FromProductId, edge.ToProductId, edge.EdgeId));
}
