namespace BasicMethod.GraphKernel;

/// <summary>多源有向图遍历。根计入预算；IncludeRoot 只控制结果列表是否包含根。</summary>
public static class GraphTraversal
{
    public static GraphWalkResult<TNode> BreadthFirst<TNode>(
        IEnumerable<TNode> nodes,
        IEnumerable<GraphArc<TNode>> arcs,
        IEnumerable<TNode> roots,
        GraphWalkOptions options,
        IEqualityComparer<TNode>? equality = null,
        IComparer<TNode>? order = null) where TNode : notnull
    {
        var context = new TraversalContext<TNode>(nodes, arcs, equality, order, options);
        if (options.MaxNodes < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxNodes 不得为负。");
        if (options.MaxDepth < 1) throw new ArgumentOutOfRangeException(nameof(options), "MaxDepth 根深度为 1，必须大于零。");

        var discovered = new HashSet<TNode>(context.Equality);
        var collected = new List<(TNode Node, int Depth)>();
        var rootQueue = context.Sort ? roots.Distinct(context.Equality).OrderBy(n => n, context.Order).ToArray() : roots.Distinct(context.Equality).ToArray();

        foreach (var root in rootQueue)
        {
            if (!context.Known.Contains(root)) continue;
            if (discovered.Count >= options.MaxNodes)
            {
                context.Truncated = true;
                break;
            }

            if (discovered.Add(root))
                collected.Add((root, 1));
        }

        var frontier = collected.ToArray();
        while (frontier.Length > 0)
        {
            var next = new List<(TNode Node, int Depth)>();
            foreach (var (node, depth) in frontier)
            {
                var children = context.Children(node);
                if (depth >= options.MaxDepth)
                {
                    if (children.Any(child => !discovered.Contains(child)))
                        context.Truncated = true;
                    continue;
                }

                foreach (var child in children)
                {
                    if (discovered.Contains(child)) continue;
                    if (discovered.Count >= options.MaxNodes)
                    {
                        context.Truncated = true;
                        break;
                    }

                    discovered.Add(child);
                    collected.Add((child, depth + 1));
                    next.Add((child, depth + 1));
                }
            }

            frontier = next.ToArray();
        }

        var reached = collected.Select(x => x.Node).ToArray();
        TNode? cycleNode = default;
        if (options.DetectCycles)
        {
            var topology = GraphTopologyKernel.Kahn(
                reached,
                context.Arcs,
                context.Equality,
                context.Order,
                stableReadyOrder: false);
            if (topology.HasCycle && topology.Remaining.Count > 0)
            {
                cycleNode = topology.Remaining[0];
                context.HasCycle = true;
            }
        }

        var result = options.IncludeRoot ? reached : reached.Where(n => !rootQueue.Contains(n, context.Equality)).ToArray();
        return new GraphWalkResult<TNode>(result, context.Truncated, context.HasCycle, cycleNode);
    }

    public static GraphWalkResult<TNode> DepthFirst<TNode>(
        IEnumerable<TNode> nodes,
        IEnumerable<GraphArc<TNode>> arcs,
        IEnumerable<TNode> roots,
        GraphWalkOptions options,
        IEqualityComparer<TNode>? equality = null,
        IComparer<TNode>? order = null) where TNode : notnull
    {
        var context = new TraversalContext<TNode>(nodes, arcs, equality, order, options);
        if (options.MaxNodes < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxNodes 不得为负。");
        if (options.MaxDepth < 1) throw new ArgumentOutOfRangeException(nameof(options), "MaxDepth 根深度为 1，必须大于零。");

        var rootsArray = roots.Distinct(context.Equality).ToArray();
        var visited = new HashSet<TNode>(context.Equality);
        var onPath = new HashSet<TNode>(context.Equality);
        var output = new List<TNode>();
        var rootSet = new HashSet<TNode>(rootsArray, context.Equality);

        foreach (var root in rootsArray)
        {
            if (context.HasCycle || context.Truncated) break;
            if (!context.Known.Contains(root) || visited.Contains(root)) continue;
            if (visited.Count >= options.MaxNodes)
            {
                context.Truncated = true;
                break;
            }

            visited.Add(root);
            Visit(root, 1, isRoot: true);
        }

        return new GraphWalkResult<TNode>(
            output,
            context.Truncated,
            context.HasCycle,
            context.CycleNode);

        void Visit(TNode node, int depth, bool isRoot)
        {
            onPath.Add(node);
            if ((options.IncludeRoot || !isRoot) && !rootSet.Contains(node))
                output.Add(node);
            else if (options.IncludeRoot && isRoot)
                output.Add(node);

            var children = context.Children(node);
            if (depth >= options.MaxDepth)
            {
                if (children.Any(child => !visited.Contains(child)))
                    context.Truncated = true;
            }
            else
            {
                foreach (var child in children)
                {
                    if (options.DetectCycles && onPath.Contains(child))
                    {
                        context.HasCycle = true;
                        context.CycleNode = child;
                        break;
                    }

                    if (!visited.Add(child)) continue;
                    if (visited.Count > options.MaxNodes)
                    {
                        visited.Remove(child);
                        context.Truncated = true;
                        break;
                    }

                    Visit(child, depth + 1, isRoot: false);
                    if (context.HasCycle || context.Truncated) break;
                }
            }

            onPath.Remove(node);
        }
    }

    private sealed class TraversalContext<TNode> where TNode : notnull
    {
        public readonly IEqualityComparer<TNode> Equality;
        public readonly IComparer<TNode> Order;
        public readonly HashSet<TNode> Known;
        public readonly IReadOnlyList<GraphArc<TNode>> Arcs;
        private readonly Dictionary<TNode, List<TNode>> _adjacency;
        private readonly bool _sort;

        public TraversalContext(
            IEnumerable<TNode> nodes,
            IEnumerable<GraphArc<TNode>> arcs,
            IEqualityComparer<TNode>? equality,
            IComparer<TNode>? order,
            GraphWalkOptions options)
        {
            Equality = equality ?? EqualityComparer<TNode>.Default;
            Order = order ?? Comparer<TNode>.Default;
            Known = new HashSet<TNode>(nodes, Equality);
            Arcs = arcs.Where(a => Known.Contains(a.From) && Known.Contains(a.To)).ToArray();
            _adjacency = Known.ToDictionary(n => n, _ => new List<TNode>(), Equality);
            _sort = options.SortNeighbors;

            foreach (var arc in Arcs)
                _adjacency[arc.From].Add(arc.To);
        }

        public bool Sort => _sort;
        public bool Truncated { get; set; }
        public bool HasCycle { get; set; }
        public TNode? CycleNode { get; set; }

        public IReadOnlyList<TNode> Children(TNode node)
        {
            if (!_adjacency.TryGetValue(node, out var children))
                return [];

            if (_sort)
                children.Sort(Order);
            return children;
        }
    }
}
