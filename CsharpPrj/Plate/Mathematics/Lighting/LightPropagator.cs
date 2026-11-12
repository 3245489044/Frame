using System;
using Modules.Compute.Layout;

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// 方块光照传播（天空光按列截断 + 方块光 6 邻接 BFS）。
/// <para>输入只有「不透明」与「自发光」两个正交数组，不含方块身份/游戏语义；输出每格光强。</para>
/// <para>在 (chunkSize+2)³ 的 halo 上求解，因此跨块边界连续；结果确定性（BFS 顺序固定）。</para>
/// </summary>
public static class LightPropagator
{
    public const byte MaxLight = 15;

    // 线程私有池（Solve 在 worker 线程调用，租与还在同一线程完成）：队列存储按 (int, dim³) 分桶复用。
    [ThreadStatic]
    private static ScratchPool? _queuePool;

    /// <param name="dim">立方体边长（= chunkSize + 2）。</param>
    /// <param name="opaque">每格是否不透明（非 0 即不透明），长度 ≥ dim³。</param>
    /// <param name="emission">每格自发光强度 0..15，长度 ≥ dim³。</param>
    /// <param name="light">输出光强，长度 ≥ dim³。</param>
    public static void Solve(int dim, ReadOnlySpan<byte> opaque, ReadOnlySpan<byte> emission, Span<byte> light)
    {
        if (dim <= 0) throw new ArgumentOutOfRangeException(nameof(dim));
        int volume = dim * dim * dim;
        if (opaque.Length < volume)
            throw new ArgumentException("opaque 数组不足 dim³", nameof(opaque));
        if (emission.Length < volume)
            throw new ArgumentException("emission 数组不足 dim³", nameof(emission));
        if (light.Length < volume)
            throw new ArgumentException("light 输出不足 dim³", nameof(light));

        light.Slice(0, volume).Clear();

        // 天光：从顶部向下，遇到不透明方块后该列归零。
        for (int z = 0; z < dim; z++)
        for (int x = 0; x < dim; x++)
        {
            byte sky = MaxLight;
            for (int y = dim - 1; y >= 0; y--)
            {
                int index = x + dim * (y + dim * z);
                if (opaque[index] != 0)
                    sky = 0;
                light[index] = sky;
            }
        }

        // 方块光：以发光格为源，向非不透明邻接扩散，逐级衰减 1。
        // 队列语义严格 FIFO（与旧 Queue<int> 同入队点、同出队点），池化只换存储不换访问序。
        var pool = _queuePool ??= new ScratchPool();
        ScratchBuffer<int> lease = pool.Rent<int>(volume);
        try
        {
            Span<int> queue = lease.Span;
            int head = 0;
            int count = 0;

            for (int z = 0; z < dim; z++)
            for (int y = 0; y < dim; y++)
            for (int x = 0; x < dim; x++)
            {
                int index = x + dim * (y + dim * z);
                byte value = Math.Min(emission[index], MaxLight);
                if (value <= light[index]) continue;
                light[index] = value;
                Push(ref queue, ref lease, pool, ref head, ref count, index);
            }

            while (count > 0)
            {
                int index = queue[head];
                head = head + 1 == queue.Length ? 0 : head + 1;
                count--;

                int level = light[index];
                if (level <= 1) continue;

                int x = index % dim;
                int y = (index / dim) % dim;
                int z = index / (dim * dim);

                for (int axis = 0; axis < 3; axis++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int nx = x, ny = y, nz = z;
                    if (axis == 0) nx += sign;
                    else if (axis == 1) ny += sign;
                    else nz += sign;
                    if (nx < 0 || nx >= dim || ny < 0 || ny >= dim || nz < 0 || nz >= dim) continue;

                    int nIndex = nx + dim * (ny + dim * nz);
                    if (opaque[nIndex] != 0) continue;

                    byte next = (byte)(level - 1);
                    if (next <= light[nIndex]) continue;
                    light[nIndex] = next;
                    Push(ref queue, ref lease, pool, ref head, ref count, nIndex);
                }
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>
    /// 严格 FIFO 入队（环形）；同一格可因光强提升多次入队，故容量用满时按 2 倍重租并线性化拷贝。
    /// <para>旧租约在重租后立刻在同线程归还；外层 <c>finally</c> 归还最终租约。</para>
    /// </summary>
    private static void Push(
        ref Span<int> queue, ref ScratchBuffer<int> lease, ScratchPool pool, ref int head, ref int count, int value)
    {
        if (count == queue.Length)
        {
            var bigger = pool.Rent<int>(queue.Length * 2);
            Span<int> target = bigger.Span;
            for (int i = 0; i < count; i++)
                target[i] = queue[(head + i) % queue.Length];
            lease.Dispose();
            lease = bigger;
            queue = target;
            head = 0;
        }

        queue[(head + count) % queue.Length] = value;
        count++;
    }
}
