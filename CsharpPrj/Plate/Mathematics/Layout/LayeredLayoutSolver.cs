namespace MathematicalAlgorithms.Layout;

/// <summary>布局节点（中性数据）：身份 + 组 + 稳定顺序。尺寸/间距由策略统一给出。</summary>
public readonly record struct LayeredLayoutNode(
    string Id,
    string GroupId,
    int GroupOrder,
    int Order);

/// <summary>布局边（中性数据）：端点 + 稳定排序键。</summary>
public readonly record struct LayeredLayoutEdge(
    string SourceId,
    string TargetId,
    string EdgeId = "",
    string Kind = "");

/// <summary>分层布局策略（纯参数，无业务词表）。</summary>
public readonly record struct LayeredLayoutPolicy(
    float CellWidthCm,
    float CellHeightCm,
    float Spacing,
    float LayerSpacing,
    int MaxNodes,
    int Iterations,
    float Repulsion,
    float Spring,
    float Damping,
    float SectorSweep,
    float MinRadiusCm,
    float MaxRadiusCm);

/// <summary>单节点解算结果（输入顺序）。</summary>
public readonly record struct LayeredLayoutPosition(string Id, float X, float Y, float Z);

/// <summary>解算诊断（纯数据）。</summary>
public readonly record struct LayeredLayoutOutcome(
    bool FellBack,
    int NodeCount,
    int LayerCount,
    long Seed,
    int Iterations,
    float MinSpacingCm,
    float RadiusP95Cm);

public sealed record LayeredLayoutResult(
    IReadOnlyList<LayeredLayoutPosition> Positions,
    LayeredLayoutOutcome Outcome);

/// <summary>
/// 确定性分层力导向布局（矩阵域通用算法，无 Card/图语义）：
/// 组 → 层，z 由层索引给定；层内网格初值 + FR 变体（局部斥力/边引力/层心引力），
/// 线性降温与收敛阈值提前结束，收敛后按面积预算归一化半径并做确定性间距松弛；
/// 超过 <see cref="LayeredLayoutPolicy.MaxNodes"/> 回退到确定性层/扇区布局。
/// <para>无 RNG、无时钟、无并发、不依赖字典迭代顺序；输入重排或重复调用得到同一组坐标。</para>
/// </summary>
public static class LayeredLayoutSolver
{
    /// <summary>迭代收敛阈值（cm）：单步最大位移或合力低于此值即提前结束。</summary>
    public const float ConvergenceCm = 0.5f;

    /// <summary>层内相邻最小间距比例（≥ 0.6 × 单元宽）。</summary>
    public const float MinimumSpacingRatio = 0.6f;

    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;
    private const float Gravity = 0.1f;
    private const float TwoPi = 6.2831855f;

    /// <summary>解算分层布局（含规模回退）。输入节点的既有顺序不参与结果（层内与层间均重新稳定排序）。</summary>
    public static LayeredLayoutResult Solve(
        IReadOnlyList<LayeredLayoutNode> nodes,
        IReadOnlyList<LayeredLayoutEdge>? edges,
        LayeredLayoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        int count = nodes.Count;
        if (count == 0)
        {
            return new LayeredLayoutResult(
                Array.Empty<LayeredLayoutPosition>(),
                new LayeredLayoutOutcome(false, 0, 0, 0, 0, 0f, 0f));
        }

        Validate(policy);
        int maxNodes = policy.MaxNodes > 0 ? policy.MaxNodes : 512;
        int iterationCap = policy.Iterations > 0 ? policy.Iterations : 300;
        float spacing = MathF.Max(0f, policy.Spacing);

        var layers = BuildLayers(nodes, out int[] layerOfNode, out int[] localOfNode);
        ulong seed = ComputeSeed(nodes);

        var xs = new float[count];
        var ys = new float[count];
        var zs = new float[count];
        for (int i = 0; i < count; i++)
            zs[i] = -layerOfNode[i] * policy.LayerSpacing;

        bool fellBack = count > maxNodes;
        int iterationsRun = 0;

        if (fellBack)
        {
            PlaceSectors(layers, xs, ys, spacing, policy, seed);
        }
        else
        {
            var adjacency = BuildAdjacency(edges, nodes);
            float repulsion = policy.Repulsion > 0f ? policy.Repulsion : 1f;
            float spring = policy.Spring > 0f ? policy.Spring : 1f;
            float damping = policy.Damping > 0f && policy.Damping <= 1f ? policy.Damping : 0.9f;

            foreach (var layer in layers)
            {
                iterationsRun = Math.Max(
                    iterationsRun,
                    SolveLayer(
                        layer, adjacency, layerOfNode, localOfNode,
                        xs, ys, spacing, iterationCap, seed,
                        repulsion, spring, damping, policy));
            }
        }

        var positions = new LayeredLayoutPosition[count];
        for (int i = 0; i < count; i++)
            positions[i] = new LayeredLayoutPosition(nodes[i].Id, xs[i], ys[i], zs[i]);

        var outcome = new LayeredLayoutOutcome(
            fellBack,
            count,
            layers.Count,
            (long)seed,
            iterationsRun,
            MeasureMinSpacing(layers, xs, ys),
            MeasureRadiusP95(layers, xs, ys));

        return new LayeredLayoutResult(positions, outcome);
    }

    private static void Validate(in LayeredLayoutPolicy policy)
    {
        if (!(policy.CellWidthCm > 0f) || float.IsNaN(policy.CellWidthCm))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.CellWidthCm, "单元宽必须为正");
        if (!(policy.CellHeightCm > 0f) || float.IsNaN(policy.CellHeightCm))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.CellHeightCm, "单元高必须为正");
        if (!(policy.MinRadiusCm > 0f) || float.IsNaN(policy.MinRadiusCm))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.MinRadiusCm, "最小半径必须为正");
        if (!(policy.MaxRadiusCm >= policy.MinRadiusCm) || float.IsNaN(policy.MaxRadiusCm))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.MaxRadiusCm, "最大半径不得小于最小半径");
        if (float.IsNaN(policy.LayerSpacing))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.LayerSpacing, "层间距不能是 NaN");
    }

    private sealed class Layer
    {
        public Layer(string groupId) => GroupId = groupId;

        public string GroupId { get; }

        public int Index { get; set; }

        public List<int> Nodes { get; } = new();
    }

    /// <summary>
    /// 组 → 层：根层（无组）固定在前，其余按（组序, GroupId ordinal）排序；
    /// 只为有节点的组建层。同时产出节点 →（层索引, 层内下标）映射。
    /// </summary>
    private static List<Layer> BuildLayers(
        IReadOnlyList<LayeredLayoutNode> nodes,
        out int[] layerOfNode,
        out int[] localOfNode)
    {
        var groupOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            string groupId = nodes[i].GroupId ?? string.Empty;
            if (!groupOrder.ContainsKey(groupId))
                groupOrder[groupId] = nodes[i].GroupOrder;
        }

        var layers = new List<Layer>();
        var byGroup = new Dictionary<string, Layer>(StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            string groupId = nodes[i].GroupId ?? string.Empty;
            if (!byGroup.TryGetValue(groupId, out var layer))
            {
                layer = new Layer(groupId);
                byGroup[groupId] = layer;
                layers.Add(layer);
            }

            layer.Nodes.Add(i);
        }

        layers.Sort((left, right) =>
        {
            int leftRoot = left.GroupId.Length == 0 ? 0 : 1;
            int rightRoot = right.GroupId.Length == 0 ? 0 : 1;
            if (leftRoot != rightRoot) return leftRoot - rightRoot;

            int leftOrder = groupOrder.TryGetValue(left.GroupId, out int lo) ? lo : int.MaxValue;
            int rightOrder = groupOrder.TryGetValue(right.GroupId, out int ro) ? ro : int.MaxValue;
            if (leftOrder != rightOrder) return leftOrder - rightOrder;

            return string.CompareOrdinal(left.GroupId, right.GroupId);
        });

        layerOfNode = new int[nodes.Count];
        localOfNode = new int[nodes.Count];
        for (int layerIndex = 0; layerIndex < layers.Count; layerIndex++)
        {
            var layer = layers[layerIndex];
            layer.Index = layerIndex;
            layer.Nodes.Sort((left, right) =>
            {
                int byOrder = nodes[left].Order.CompareTo(nodes[right].Order);
                return byOrder != 0
                    ? byOrder
                    : string.CompareOrdinal(nodes[left].Id ?? string.Empty, nodes[right].Id ?? string.Empty);
            });

            for (int local = 0; local < layer.Nodes.Count; local++)
            {
                int node = layer.Nodes[local];
                layerOfNode[node] = layerIndex;
                localOfNode[node] = local;
            }
        }

        return layers;
    }

    /// <summary>
    /// 层内无向邻接表（跨层边、悬空边、自环忽略）。
    /// 边先按（SourceId, TargetId, EdgeId, Kind）排序，保证解算与发布顺序无关。
    /// </summary>
    private static List<int>[] BuildAdjacency(
        IReadOnlyList<LayeredLayoutEdge>? edges,
        IReadOnlyList<LayeredLayoutNode> nodes)
    {
        var adjacency = new List<int>[nodes.Count];
        for (int i = 0; i < adjacency.Length; i++)
            adjacency[i] = new List<int>(2);

        if (edges is null || edges.Count == 0) return adjacency;

        var index = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            string id = nodes[i].Id ?? string.Empty;
            if (!index.ContainsKey(id)) index[id] = i;
        }

        var sorted = new LayeredLayoutEdge[edges.Count];
        int valid = 0;
        for (int i = 0; i < edges.Count; i++)
            sorted[valid++] = edges[i];

        Array.Sort(sorted, 0, valid, Comparer<LayeredLayoutEdge>.Create(static (left, right) =>
        {
            int bySource = string.CompareOrdinal(left.SourceId ?? string.Empty, right.SourceId ?? string.Empty);
            if (bySource != 0) return bySource;

            int byTarget = string.CompareOrdinal(left.TargetId ?? string.Empty, right.TargetId ?? string.Empty);
            if (byTarget != 0) return byTarget;

            int byId = string.CompareOrdinal(left.EdgeId ?? string.Empty, right.EdgeId ?? string.Empty);
            return byId != 0
                ? byId
                : string.CompareOrdinal(left.Kind ?? string.Empty, right.Kind ?? string.Empty);
        }));

        for (int i = 0; i < valid; i++)
        {
            var edge = sorted[i];
            if (!index.TryGetValue(edge.SourceId ?? string.Empty, out int source) ||
                !index.TryGetValue(edge.TargetId ?? string.Empty, out int target) ||
                source == target)
            {
                continue;
            }

            adjacency[source].Add(target);
            adjacency[target].Add(source);
        }

        return adjacency;
    }

    /// <summary>
    /// 解算单层：网格初值 + FR 变体（局部斥力/边引力/层心引力），
    /// 线性降温、单步位移/合力低于阈值提前收敛；
    /// 收敛后按面积预算归一化层心半径并做确定性间距松弛。
    /// </summary>
    private static int SolveLayer(
        Layer layer,
        List<int>[] adjacency,
        int[] layerOfNode,
        int[] localOfNode,
        float[] xs,
        float[] ys,
        float spacing,
        int iterationCap,
        ulong seed,
        float repulsion,
        float spring,
        float damping,
        in LayeredLayoutPolicy policy)
    {
        int localCount = layer.Nodes.Count;
        if (localCount == 0) return 0;

        var local = new int[localCount];
        for (int i = 0; i < localCount; i++)
            local[i] = layer.Nodes[i];

        int cols = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(localCount)));
        int rows = (int)MathF.Ceiling(localCount / (float)cols);
        float pitchX = policy.CellWidthCm + spacing;
        float pitchY = policy.CellHeightCm + spacing;
        float phase = PhaseOf(seed, layer.Index);
        float cos = MathF.Cos(phase);
        float sin = MathF.Sin(phase);
        for (int i = 0; i < localCount; i++)
        {
            int row = i / cols;
            int col = i % cols;
            float gridX = (col - (cols - 1) * 0.5f) * pitchX;
            float gridY = ((rows - 1) * 0.5f - row) * pitchY;
            xs[local[i]] = gridX * cos - gridY * sin;
            ys[local[i]] = gridX * sin + gridY * cos;
        }

        if (localCount == 1)
        {
            xs[local[0]] = 0f;
            ys[local[0]] = 0f;
            return 0;
        }

        float k = MathF.Sqrt(pitchX * pitchY);
        float minDistance = policy.CellWidthCm * MinimumSpacingRatio;
        float targetRadius = ResolveTargetRadius(localCount, minDistance, policy);
        float extent = MathF.Max(
            targetRadius * 1.35f,
            0.75f * MathF.Sqrt(localCount) * MathF.Max(pitchX, pitchY)) + k;
        var repulsionGrid = new CellGrid(localCount, k, extent);
        var separationGrid = new CellGrid(localCount, minDistance, extent * 1.35f);

        float temperature = 0.5f * k * MathF.Sqrt(localCount);
        float initialTemperature = temperature;

        var forcesX = new float[localCount];
        var forcesY = new float[localCount];
        int iterations = 0;

        for (int step = 0; step < iterationCap; step++)
        {
            iterations = step + 1;
            Array.Clear(forcesX, 0, localCount);
            Array.Clear(forcesY, 0, localCount);
            repulsionGrid.Clear();
            for (int i = 0; i < localCount; i++)
            {
                int node = local[i];
                repulsionGrid.Insert(i, xs[node], ys[node]);
            }

            // 斥力：只在 3×3 邻域内近似（长程约束由归一化与层心引力负责）。
            for (int i = 0; i < localCount; i++)
            {
                int node = local[i];
                int cellX = repulsionGrid.CellX(xs[node]);
                int cellY = repulsionGrid.CellY(ys[node]);
                for (int offsetY = -1; offsetY <= 1; offsetY++)
                {
                    for (int offsetX = -1; offsetX <= 1; offsetX++)
                    {
                        int other = repulsionGrid.Head(cellX + offsetX, cellY + offsetY);
                        while (other >= 0)
                        {
                            if (other != i)
                            {
                                int otherNode = local[other];
                                float dx = xs[node] - xs[otherNode];
                                float dy = ys[node] - ys[otherNode];
                                float distance = MathF.Sqrt(dx * dx + dy * dy);
                                if (distance < 1e-4f)
                                {
                                    // 完全重合时用下标派生确定性方向，避免除零与 NaN。
                                    dx = (i & 1) == 0 ? 1f : -1f;
                                    dy = (other & 1) == 0 ? 1f : -1f;
                                    distance = 1.4142136f;
                                }

                                float magnitude = repulsion * k * k / distance;
                                forcesX[i] += dx / distance * magnitude;
                                forcesY[i] += dy / distance * magnitude;
                            }

                            other = repulsionGrid.Next[other];
                        }
                    }
                }
            }

            // 边引力：只对同层端点生效；跨层边不参与（z 由层索引给定）。
            for (int i = 0; i < localCount; i++)
            {
                int node = local[i];
                foreach (int other in adjacency[node])
                {
                    if (layerOfNode[other] != layer.Index) continue;

                    int localOther = localOfNode[other];
                    if (localOther <= i) continue;

                    int otherNode = local[localOther];
                    float dx = xs[otherNode] - xs[node];
                    float dy = ys[otherNode] - ys[node];
                    float distance = MathF.Sqrt(dx * dx + dy * dy);
                    if (distance < 1e-4f) continue;

                    float magnitude = spring * distance * distance / k;
                    float unitX = dx / distance;
                    float unitY = dy / distance;
                    forcesX[i] += unitX * magnitude;
                    forcesY[i] += unitY * magnitude;
                    forcesX[localOther] -= unitX * magnitude;
                    forcesY[localOther] -= unitY * magnitude;
                }
            }

            float maxDelta = 0f;
            float maxForce = 0f;
            for (int i = 0; i < localCount; i++)
            {
                int node = local[i];
                forcesX[i] -= xs[node] * Gravity;
                forcesY[i] -= ys[node] * Gravity;

                float forceX = forcesX[i];
                float forceY = forcesY[i];
                float length = MathF.Sqrt(forceX * forceX + forceY * forceY);
                if (length < 1e-4f) continue;

                if (length > maxForce) maxForce = length;

                float stepLength = MathF.Min(length, temperature) * damping;
                xs[node] += forceX / length * stepLength;
                ys[node] += forceY / length * stepLength;
                if (stepLength > maxDelta) maxDelta = stepLength;
            }

            // 位移或合力任一低于阈值即视为收敛：低温阶段位移会被压到 0，单看位移会永远跑满上限。
            if (maxDelta < ConvergenceCm || maxForce < ConvergenceCm) break;

            temperature = initialTemperature * (1f - iterations / (float)iterationCap);
        }

        CenterAndScale(local, xs, ys, targetRadius);
        RelaxSpacing(local, xs, ys, separationGrid, minDistance, targetRadius * 1.3f, 32);

        return iterations;
    }

    /// <summary>确定性层/扇区布局：组 → 层，层内按 Order 由内向外分环、按固定角步长占扇区。</summary>
    private static void PlaceSectors(
        List<Layer> layers,
        float[] xs,
        float[] ys,
        float spacing,
        in LayeredLayoutPolicy policy,
        ulong seed)
    {
        float sweep = policy.SectorSweep > 0f ? MathF.Min(policy.SectorSweep, TwoPi) : TwoPi;
        float pitch = policy.CellWidthCm + spacing;
        float ringGap = policy.CellHeightCm + spacing;

        foreach (var layer in layers)
        {
            float phase = PhaseOf(seed, layer.Index);
            int placed = 0;
            float radius = policy.MinRadiusCm;
            while (placed < layer.Nodes.Count && radius < 1_000_000f)
            {
                int capacity = Math.Max(1, (int)MathF.Floor(sweep * radius / pitch));
                float step = sweep / capacity;
                for (int slot = 0; slot < capacity && placed < layer.Nodes.Count; slot++, placed++)
                {
                    int node = layer.Nodes[placed];
                    float angle = -sweep * 0.5f + (slot + 0.5f) * step + phase;
                    xs[node] = MathF.Sin(angle) * radius;
                    ys[node] = MathF.Cos(angle) * radius;
                }

                radius += ringGap;
            }

            // 容量规划失效的兜底：剩余节点落在层心，保证每个节点都有确定坐标。
            for (; placed < layer.Nodes.Count; placed++)
            {
                xs[layer.Nodes[placed]] = 0f;
                ys[layer.Nodes[placed]] = 0f;
            }
        }
    }

    private static float PhaseOf(ulong seed, int layerIndex)
    {
        // 取种子中段 12 bit 映射到 [0, 2π)，再加层索引错开；纯确定性，无 RNG。
        float unit = ((seed >> 7) & 0xFFF) / 4096f;
        return unit * TwoPi + layerIndex * 0.37f;
    }

    /// <summary>FNV-1a 64（按节点 Id ordinal 排序后逐 UTF-16 码元两字节喂入；分隔符防拼接碰撞）。</summary>
    private static ulong ComputeSeed(IReadOnlyList<LayeredLayoutNode> nodes)
    {
        var ids = new string[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
            ids[i] = nodes[i].Id ?? string.Empty;

        Array.Sort(ids, StringComparer.Ordinal);
        ulong hash = FnvOffsetBasis;
        foreach (string id in ids)
        {
            foreach (char ch in id)
            {
                hash ^= (byte)(ch & 0xFF);
                hash *= FnvPrime;
                hash ^= (byte)(ch >> 8);
                hash *= FnvPrime;
            }

            hash ^= 0x1F;
            hash *= FnvPrime;
        }

        return hash;
    }

    /// <summary>平移到层心并把 P95 半径缩放到目标半径。</summary>
    private static void CenterAndScale(int[] local, float[] xs, float[] ys, float targetRadius)
    {
        int count = local.Length;
        if (count == 0) return;

        float centerX = 0f;
        float centerY = 0f;
        foreach (int node in local)
        {
            centerX += xs[node];
            centerY += ys[node];
        }

        centerX /= count;
        centerY /= count;
        foreach (int node in local)
        {
            xs[node] -= centerX;
            ys[node] -= centerY;
        }

        if (count < 2)
        {
            xs[local[0]] = 0f;
            ys[local[0]] = 0f;
            return;
        }

        var radii = new float[count];
        for (int i = 0; i < count; i++)
        {
            int node = local[i];
            radii[i] = MathF.Sqrt(xs[node] * xs[node] + ys[node] * ys[node]);
        }

        float p95 = Percentile(radii, 0.95f);
        if (p95 < 1e-3f) return;

        float scale = targetRadius / p95;
        for (int i = 0; i < count; i++)
        {
            int node = local[i];
            xs[node] *= scale;
            ys[node] *= scale;
        }
    }

    /// <summary>
    /// 确定性间距松弛：只处理小于 <paramref name="minDistance"/> 的相邻对，对称推开并夹回半径上限。
    /// 定长网格 + 下标顺序，结果与输入顺序无关。
    /// </summary>
    private static void RelaxSpacing(
        int[] local,
        float[] xs,
        float[] ys,
        CellGrid grid,
        float minDistance,
        float maxRadius,
        int passes)
    {
        int count = local.Length;
        if (count < 2) return;

        var pushX = new float[count];
        var pushY = new float[count];
        float minDistanceSquared = minDistance * minDistance;

        for (int pass = 0; pass < passes; pass++)
        {
            grid.Clear();
            for (int i = 0; i < count; i++)
            {
                int node = local[i];
                grid.Insert(i, xs[node], ys[node]);
            }

            Array.Clear(pushX, 0, count);
            Array.Clear(pushY, 0, count);
            bool moved = false;
            for (int i = 0; i < count; i++)
            {
                int node = local[i];
                int cellX = grid.CellX(xs[node]);
                int cellY = grid.CellY(ys[node]);
                for (int offsetY = -1; offsetY <= 1; offsetY++)
                {
                    for (int offsetX = -1; offsetX <= 1; offsetX++)
                    {
                        int other = grid.Head(cellX + offsetX, cellY + offsetY);
                        while (other >= 0)
                        {
                            if (other > i)
                            {
                                int otherNode = local[other];
                                float dx = xs[otherNode] - xs[node];
                                float dy = ys[otherNode] - ys[node];
                                float distanceSquared = dx * dx + dy * dy;
                                if (distanceSquared < minDistanceSquared)
                                {
                                    float distance = MathF.Sqrt(distanceSquared);
                                    if (distance < 1e-4f)
                                    {
                                        dx = ((i + other) & 1) == 0 ? 1f : -1f;
                                        dy = ((i + other) & 2) == 0 ? 1f : -1f;
                                        distance = 1.4142136f;
                                    }

                                    float halfOverlap = (minDistance - distance) * 0.5f;
                                    float unitX = dx / distance;
                                    float unitY = dy / distance;
                                    pushX[i] -= unitX * halfOverlap;
                                    pushY[i] -= unitY * halfOverlap;
                                    pushX[other] += unitX * halfOverlap;
                                    pushY[other] += unitY * halfOverlap;
                                    moved = true;
                                }
                            }

                            other = grid.Next[other];
                        }
                    }
                }
            }

            if (!moved) break;

            for (int i = 0; i < count; i++)
            {
                int node = local[i];
                float nextX = xs[node] + pushX[i];
                float nextY = ys[node] + pushY[i];
                float radius = MathF.Sqrt(nextX * nextX + nextY * nextY);
                if (radius > maxRadius)
                {
                    float scale = maxRadius / radius;
                    nextX *= scale;
                    nextY *= scale;
                }

                xs[node] = nextX;
                ys[node] = nextY;
            }
        }
    }

    /// <summary>层内最小平面间距（cm）；用于诊断。</summary>
    private static float MeasureMinSpacing(List<Layer> layers, float[] xs, float[] ys)
    {
        float minSquared = float.MaxValue;
        foreach (var layer in layers)
        {
            for (int i = 0; i < layer.Nodes.Count; i++)
            {
                int left = layer.Nodes[i];
                for (int j = i + 1; j < layer.Nodes.Count; j++)
                {
                    int right = layer.Nodes[j];
                    float dx = xs[left] - xs[right];
                    float dy = ys[left] - ys[right];
                    float squared = dx * dx + dy * dy;
                    if (squared < minSquared) minSquared = squared;
                }
            }
        }

        return minSquared == float.MaxValue ? 0f : MathF.Sqrt(minSquared);
    }

    /// <summary>层心半径 P95（cm）；用于诊断。</summary>
    private static float MeasureRadiusP95(List<Layer> layers, float[] xs, float[] ys)
    {
        int count = 0;
        foreach (var layer in layers) count += layer.Nodes.Count;
        if (count == 0) return 0f;

        var radii = new float[count];
        int index = 0;
        foreach (var layer in layers)
        {
            foreach (int node in layer.Nodes)
                radii[index++] = MathF.Sqrt(xs[node] * xs[node] + ys[node] * ys[node]);
        }

        return Percentile(radii, 0.95f);
    }

    /// <summary>
    /// 目标半径：按 0.6×单元宽的面积预算计算，典型层落在 [MinRadius, MaxRadius]；
    /// 单层大层为保证最小间距可超过 MaxRadius（几何正确性优先于设计域）。
    /// </summary>
    private static float ResolveTargetRadius(
        int localCount, float minDistance, in LayeredLayoutPolicy policy)
    {
        float areaRadius = minDistance * MathF.Sqrt(localCount / 0.7f);
        return MathF.Max(policy.MinRadiusCm,
            MathF.Min(areaRadius, policy.MaxRadiusCm * 3f));
    }

    /// <summary>最近秩百分位（确定性，不插值）。</summary>
    private static float Percentile(float[] values, float quantile)
    {
        if (values.Length == 0) return 0f;

        Array.Sort(values);
        int index = (int)MathF.Floor((values.Length - 1) * quantile + 0.5f);
        if (index < 0) index = 0;
        else if (index >= values.Length) index = values.Length - 1;

        return values[index];
    }

    /// <summary>
    /// 定长均匀网格（桶数组 + next 链）：替代每轮 Dictionary，避免哈希开销与迭代顺序依赖。
    /// 覆盖范围 = 层内坐标上界；越界坐标夹到边界格。
    /// </summary>
    private sealed class CellGrid
    {
        private readonly int _dim;
        private readonly float _cellSize;
        private readonly float _origin;
        private readonly float _scale;

        public CellGrid(int capacity, float cellSize, float extent)
        {
            _cellSize = MathF.Max(1f, cellSize);
            _origin = -extent;
            _scale = 1f / _cellSize;
            _dim = Math.Max(1, (int)MathF.Ceiling(extent * 2f / _cellSize) + 1);
            Heads = new int[_dim * _dim];
            Next = new int[capacity];
        }

        public int[] Heads { get; }

        public int[] Next { get; }

        public void Clear() => Array.Fill(Heads, -1);

        public void Insert(int index, float x, float y)
        {
            int slot = CellY(y) * _dim + CellX(x);
            Next[index] = Heads[slot];
            Heads[slot] = index;
        }

        public int CellX(float x) => Clamp((int)MathF.Floor((x - _origin) * _scale));

        public int CellY(float y) => Clamp((int)MathF.Floor((y - _origin) * _scale));

        public int Head(int cellX, int cellY)
        {
            if (cellX < 0 || cellY < 0 || cellX >= _dim || cellY >= _dim) return -1;
            return Heads[cellY * _dim + cellX];
        }

        private int Clamp(int value)
        {
            if (value < 0) return 0;
            return value >= _dim ? _dim - 1 : value;
        }
    }
}
