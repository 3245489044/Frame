using System;

namespace MathematicalAlgorithms.Solvers;

/// <summary>
/// 接触冲量 LCP（投影高斯–赛德尔）：<c>j ≥ 0</c>，<c>vn + j/m ≥ 0</c>，<c>j·(vn + j/m) = 0</c>。
/// <para>本签名是逐接触对角问题（无显式耦合矩阵）：耦合由调用方在每轮更新 <paramref name="vn"/> 提供。
/// 迭代上限与容差由调用方声明，算子不内置手感常数。</para>
/// </summary>
public static class Lcp
{
    /// <summary>返回实际迭代次数（达到容差提前结束）。</summary>
    public static int Solve(
        ReadOnlySpan<double> mass,
        ReadOnlySpan<double> vn,
        Span<double> impulse,
        int maxIterations,
        double tolerance)
    {
        int n = Math.Min(mass.Length, Math.Min(vn.Length, impulse.Length));
        if (n <= 0) return 0;
        if (maxIterations <= 0) maxIterations = 1;
        if (tolerance < 0) tolerance = 0;

        for (int i = 0; i < n; i++) impulse[i] = 0;

        int iterations = 0;
        for (; iterations < maxIterations; iterations++)
        {
            double maxDelta = 0;
            for (int i = 0; i < n; i++)
            {
                double m = mass[i];
                if (!(m > 0))
                {
                    impulse[i] = 0;
                    continue;
                }

                double j = impulse[i];
                double residual = vn[i] + j / m;
                double next = j - residual * m;
                if (next < 0) next = 0;

                double delta = Math.Abs(next - j);
                if (delta > maxDelta) maxDelta = delta;
                impulse[i] = next;
            }

            if (maxDelta <= tolerance)
            {
                iterations++;
                break;
            }
        }

        return iterations;
    }
}
