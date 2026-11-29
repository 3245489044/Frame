using MathematicalAlgorithms.Spatial;

namespace MathematicalAlgorithms.Solvers;

/// <summary>
/// 有界加权可达距离：竖直同列 0 代价，横向每步累加代价；超出 <c>maxCost</c> 的格保留
/// <c>maxCost+1</c> 作为「不可达」标记。
/// <para>确定性：种子按给定顺序、层扫描索引升序、横向邻接 −X,+X,−Z,+Z、竖直扩展 −Y,+Y。</para>
/// <para>全部缓冲由调用方提供并复用，本算子不分配数组。</para>
/// </summary>
public static class WeightedReach
{
    /// <summary>横向每步代价由逐格数组给出（如附着强度折算）；空气格代价不参与。</summary>
    public static void Propagate(
        ReadOnlySpan<byte> passable,
        ReadOnlySpan<int> horizontalStepCost,
        in VoxelGridShape shape,
        ReadOnlySpan<int> seeds,
        int maxCost,
        Span<int> cost,
        Span<int> queue,
        Span<int> stack)
    {
        PropagateCore(passable, horizontalStepCost, 0, false, shape, seeds, maxCost, cost, queue, stack);
    }

    /// <summary>横向每步固定代价（如悬臂每格 +1）。</summary>
    public static void Propagate(
        ReadOnlySpan<byte> passable,
        int horizontalStepCost,
        in VoxelGridShape shape,
        ReadOnlySpan<int> seeds,
        int maxCost,
        Span<int> cost,
        Span<int> queue,
        Span<int> stack)
    {
        PropagateCore(passable, default, horizontalStepCost, true, shape, seeds, maxCost, cost, queue, stack);
    }

    private static void PropagateCore(
        ReadOnlySpan<byte> passable,
        ReadOnlySpan<int> stepCost,
        int constantStep,
        bool useConstant,
        in VoxelGridShape shape,
        ReadOnlySpan<int> seeds,
        int maxCost,
        Span<int> cost,
        Span<int> queue,
        Span<int> stack)
    {
        var space = shape;
        int cells = Volume(space, passable.Length);
        if (cells == 0) return;
        if (!useConstant && stepCost.Length < cells)
            throw new ArgumentException($"缓冲长度 {stepCost.Length} 小于网格总格数 {cells}", nameof(stepCost));
        if (cost.Length < cells) throw new ArgumentException($"缓冲长度 {cost.Length} 小于网格总格数 {cells}", nameof(cost));
        if (queue.Length < cells) throw new ArgumentException($"缓冲长度 {queue.Length} 小于网格总格数 {cells}", nameof(queue));
        if (stack.Length < cells) throw new ArgumentException($"缓冲长度 {stack.Length} 小于网格总格数 {cells}", nameof(stack));

        int sizeX = space.SizeX;
        int sizeY = space.SizeY;
        int sizeZ = space.SizeZ;
        int layerStride = sizeX * sizeY;

        cost.Slice(0, cells).Fill(int.MaxValue);

        int seedCount = 0;
        for (int k = 0; k < seeds.Length; k++)
        {
            int index = seeds[k];
            if ((uint)index >= (uint)cells)
                throw new ArgumentOutOfRangeException(nameof(seeds), index, $"种子索引越界（合法 0..{cells - 1}）");
            if (passable[index] == 0 || cost[index] == 0) continue;
            cost[index] = 0;
            queue[seedCount++] = index;
        }

        for (int k = 0; k < seedCount; k++)
            CloseVertical(queue[k], 0, passable, cost, stack, sizeX, sizeY);

        int cap = maxCost == int.MaxValue ? int.MaxValue : maxCost + 1;
        for (int level = 0; level <= maxCost; level++)
        {
            int assigned = 0;
            for (int i = 0; i < cells; i++)
            {
                if (passable[i] == 0 || cost[i] != level) continue;

                int ix = i % sizeX;
                int rest = (i - ix) / sizeX;
                int iz = (rest - rest % sizeY) / sizeY;

                int step = useConstant ? constantStep : stepCost[i];
                if (step < 1) step = 1;

                int next = level <= int.MaxValue - step ? level + step : int.MaxValue;
                if (next > cap) next = cap;

                if (ix > 0) Assign(i - 1, next, passable, cost, queue, ref assigned);
                if (ix + 1 < sizeX) Assign(i + 1, next, passable, cost, queue, ref assigned);
                if (iz > 0) Assign(i - layerStride, next, passable, cost, queue, ref assigned);
                if (iz + 1 < sizeZ) Assign(i + layerStride, next, passable, cost, queue, ref assigned);
            }

            for (int k = 0; k < assigned; k++)
            {
                int seed = queue[k];
                CloseVertical(seed, cost[seed], passable, cost, stack, sizeX, sizeY);
            }
        }
    }

    private static void Assign(
        int index,
        int value,
        ReadOnlySpan<byte> passable,
        Span<int> cost,
        Span<int> queue,
        ref int count)
    {
        if (passable[index] == 0 || cost[index] <= value) return;
        cost[index] = value;
        queue[count++] = index;
    }

    /// <summary>竖向自由传播：同一竖直连通段共享代价，避免把柱高误算成悬挑。</summary>
    private static void CloseVertical(
        int seed,
        int value,
        ReadOnlySpan<byte> passable,
        Span<int> cost,
        Span<int> stack,
        int sizeX,
        int sizeY)
    {
        int top = 0;
        stack[top++] = seed;
        while (top > 0)
        {
            int index = stack[--top];
            int ix = index % sizeX;
            int rest = (index - ix) / sizeX;
            int iy = rest % sizeY;

            if (iy > 0) Relax(index - sizeX, value, passable, cost, stack, ref top);
            if (iy + 1 < sizeY) Relax(index + sizeX, value, passable, cost, stack, ref top);
        }
    }

    private static void Relax(
        int index,
        int value,
        ReadOnlySpan<byte> passable,
        Span<int> cost,
        Span<int> stack,
        ref int top)
    {
        if (passable[index] == 0 || cost[index] <= value) return;
        cost[index] = value;
        stack[top++] = index;
    }

    private static int Volume(in VoxelGridShape shape, int length)
    {
        if (!shape.IsValid) return 0;

        long volume = shape.Volume;
        if (volume > int.MaxValue)
            throw new NotSupportedException($"网格体素 {volume} 超出单数组上限，本算子不做分块");
        if (length < volume)
            throw new ArgumentException($"缓冲长度 {length} 小于网格总格数 {volume}", nameof(length));
        return (int)volume;
    }
}
