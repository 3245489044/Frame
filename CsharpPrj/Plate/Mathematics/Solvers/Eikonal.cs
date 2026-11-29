using System.Buffers;
using MathematicalAlgorithms.Fields;

namespace MathematicalAlgorithms.Solvers;

/// <summary>
/// 确定性测地距离（6 邻接、单位边权）：单位权 Dijkstra 退化为 BFS，按固定邻接顺序
/// <c>−X,+X,−Y,+Y,−Z,+Z</c> 与 FIFO 展开，保证同输入逐位同输出。
/// <para>输出 <paramref name="distance"/> 以「格步」为单位（0,1,2,…）；不可达为 <c>+∞</c>。
/// 调用方按 <see cref="Grid3.StepCm"/> 换算到 cm。</para>
/// <para>分配：队列从 <see cref="ArrayPool{T}"/> 租借，长度 = 格数，调用结束归还。</para>
/// </summary>
public static class Eikonal
{
    /// <summary>
    /// 从 <paramref name="seeds"/> 出发，在 <paramref name="passable"/> 非零格上求最短步数。
    /// <para>越界种子与不可通行种子被跳过；数组长度必须 ≥ <see cref="Grid3.Total"/>，否则显式抛错。</para>
    /// </summary>
    public static void Solve(
        ReadOnlySpan<byte> passable, in Grid3 grid, ReadOnlySpan<int> seeds, Span<double> distance)
    {
        int total = grid.Total;
        if (passable.Length < total)
            throw new ArgumentException($"passable 长度 {passable.Length} 小于格数 {total}", nameof(passable));
        if (distance.Length < total)
            throw new ArgumentException($"distance 长度 {distance.Length} 小于格数 {total}", nameof(distance));

        int[] queueRent = ArrayPool<int>.Shared.Rent(total);
        try
        {
            Span<double> dist = distance.Slice(0, total);
            dist.Fill(double.PositiveInfinity);

            Span<int> queue = queueRent.AsSpan(0, total);
            int tail = 0;

            for (int i = 0; i < seeds.Length; i++)
            {
                int seed = seeds[i];
                if ((uint)seed >= (uint)total || passable[seed] == 0 || dist[seed] == 0.0)
                    continue;
                dist[seed] = 0.0;
                queue[tail++] = seed;
            }

            int nx = grid.Nx;
            int ny = grid.Ny;
            int nz = grid.Nz;
            int layer = nx * ny;
            int head = 0;

            while (head < tail)
            {
                int index = queue[head++];
                double next = dist[index] + 1.0;

                int ix = index % nx;
                int rest = (index - ix) / nx;
                int iy = rest % ny;
                int iz = (rest - iy) / ny;

                if (ix > 0)
                    Relax(passable, dist, queue, ref tail, index - 1, next);
                if (ix + 1 < nx)
                    Relax(passable, dist, queue, ref tail, index + 1, next);
                if (iy > 0)
                    Relax(passable, dist, queue, ref tail, index - nx, next);
                if (iy + 1 < ny)
                    Relax(passable, dist, queue, ref tail, index + nx, next);
                if (iz > 0)
                    Relax(passable, dist, queue, ref tail, index - layer, next);
                if (iz + 1 < nz)
                    Relax(passable, dist, queue, ref tail, index + layer, next);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(queueRent);
        }
    }

    private static void Relax(
        ReadOnlySpan<byte> passable, Span<double> distance, Span<int> queue,
        ref int tail, int neighbour, double candidate)
    {
        if (passable[neighbour] == 0 || candidate >= distance[neighbour])
            return;
        distance[neighbour] = candidate;
        queue[tail++] = neighbour;
    }
}
