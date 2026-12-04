namespace BasicMethod.GraphKernel;

/// <summary>只读关系图索引与传递闭包。边保留输入顺序；节点比较默认 Ordinal。</summary>
public class RelationGraphCore<TEdge>
{
    private readonly IReadOnlyList<TEdge> _edges;
    private readonly Dictionary<string, List<TEdge>> _outgoing;
    private readonly Dictionary<string, List<TEdge>> _incoming;
    private readonly Func<TEdge, GraphArc<string>> _arc;

    public RelationGraphCore(
        IEnumerable<string> nodes,
        IEnumerable<TEdge> edges,
        Func<TEdge, GraphArc<string>> arc,
        IEqualityComparer<string>? equality = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(arc);

        Equality = equality ?? StringComparer.Ordinal;
        _arc = arc;
        var nodeSet = new HashSet<string>(nodes.Where(n => !string.IsNullOrWhiteSpace(n)), Equality);
        _edges = edges.ToArray();
        foreach (var edge in _edges)
        {
            var graphArc = Arc(edge);
            ArgumentException.ThrowIfNullOrWhiteSpace(graphArc.From);
            ArgumentException.ThrowIfNullOrWhiteSpace(graphArc.To);
            nodeSet.Add(graphArc.From);
            nodeSet.Add(graphArc.To);
        }

        Nodes = nodeSet.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        _outgoing = Nodes.ToDictionary(n => n, _ => new List<TEdge>(), Equality);
        _incoming = Nodes.ToDictionary(n => n, _ => new List<TEdge>(), Equality);

        foreach (var edge in _edges)
        {
            var graphArc = Arc(edge);
            _outgoing[graphArc.From].Add(edge);
            _incoming[graphArc.To].Add(edge);
        }
    }

    public IReadOnlyList<string> Nodes { get; }
    public IReadOnlyList<TEdge> Edges => _edges;
    public IEqualityComparer<string> Equality { get; }

    public IReadOnlyList<TEdge> Outgoing(string node)
        => _outgoing.TryGetValue(node, out var edges) ? edges : [];

    public IReadOnlyList<TEdge> Incoming(string node)
        => _incoming.TryGetValue(node, out var edges) ? edges : [];

    public GraphArc<string> Arc(TEdge edge) => _arc(edge);

    /// <summary>从 root 沿出边可达的节点，不含 root；自环不会把 root 加入结果。</summary>
    public IReadOnlyList<string> Reach(string root, bool sortResult = false)
    {
        ArgumentNullException.ThrowIfNull(root);

        var reached = new List<string>();
        var seen = new HashSet<string>(Equality) { root };
        var queue = new Queue<string>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            foreach (var edge in Outgoing(queue.Dequeue()))
            {
                var target = Arc(edge).To;
                if (!seen.Add(target)) continue;
                reached.Add(target);
                queue.Enqueue(target);
            }
        }

        return sortResult
            ? reached.OrderBy(n => n, StringComparer.Ordinal).ToArray()
            : reached;
    }
}

/// <summary>只使用节点对的字符串关系图便捷形式。</summary>
public sealed class RelationGraphCore : RelationGraphCore<GraphArc<string>>
{
    public RelationGraphCore(
        IEnumerable<string> nodes,
        IEnumerable<GraphArc<string>> edges,
        IEqualityComparer<string>? equality = null)
        : base(nodes, edges, arc => arc, equality)
    {
    }
}
