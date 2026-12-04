namespace BasicMethod.GraphKernel;

/// <summary>无领域语义的 Kahn 拓扑排序。每条弧都独立计入入度，平行边不会被错误合并。</summary>
public static class GraphTopologyKernel
{
    public static TopologicalOrder<TNode> Kahn<TNode>(
        IEnumerable<TNode> nodes,
        IEnumerable<GraphArc<TNode>> arcs,
        IEqualityComparer<TNode>? equality = null,
        IComparer<TNode>? order = null,
        bool stableReadyOrder = false,
        bool sortInitialNodes = true) where TNode : notnull
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(arcs);

        equality ??= EqualityComparer<TNode>.Default;
        order ??= Comparer<TNode>.Default;

        var allNodes = nodes.Distinct(equality).ToArray();
        var known = new HashSet<TNode>(allNodes, equality);
        var indegree = allNodes.ToDictionary(n => n, _ => 0, equality);
        var outgoing = allNodes.ToDictionary(n => n, _ => new List<TNode>(), equality);

        foreach (var arc in arcs)
        {
            if (!known.Contains(arc.From) || !known.Contains(arc.To))
                continue;

            outgoing[arc.From].Add(arc.To);
            indegree[arc.To]++;
        }

        var ready = new List<TNode>(allNodes.Where(n => indegree[n] == 0));
        if (sortInitialNodes)
            ready.Sort(order);
        var ordered = new List<TNode>(allNodes.Length);
        var readyIndex = 0;

        while (readyIndex < ready.Count)
        {
            var current = ready[readyIndex++];
            ordered.Add(current);

            var children = outgoing[current];
            if (stableReadyOrder)
                children.Sort(order);

            foreach (var next in children)
            {
                if (--indegree[next] != 0)
                    continue;

                if (!stableReadyOrder)
                {
                    ready.Add(next);
                    continue;
                }

                var position = readyIndex;
                while (position < ready.Count && order.Compare(ready[position], next) <= 0)
                    position++;
                ready.Insert(position, next);
            }
        }

        var orderedSet = new HashSet<TNode>(ordered, equality);
        var remaining = allNodes.Where(n => !orderedSet.Contains(n)).ToArray();
        if (sortInitialNodes)
            Array.Sort(remaining, order);
        return new TopologicalOrder<TNode>(ordered, remaining, remaining.Length > 0);
    }
}
