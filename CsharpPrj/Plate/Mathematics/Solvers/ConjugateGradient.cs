using System;

namespace MathematicalAlgorithms.Solvers;

/// <summary>稀疏矩阵–向量乘委托：<c>p ↦ A·p</c>。Span 参数只能用自定义委托承载（不能作 <see cref="Func{T,TResult}"/> 的类型实参）。</summary>
public delegate double[] SpanMultiply(ReadOnlySpan<double> vector);

/// <summary>
/// 稀疏线性系统共轭梯度（对称正定）：供静力学/隐式步的可选后端。
/// <para>本类只提供矩阵–向量乘委托版本，避免把矩阵存储格式强加给调用方。</para>
/// </summary>
public static class ConjugateGradient
{
    /// <summary>
    /// 解 <c>A x = b</c>；<paramref name="multiply"/> 计算 <c>A·p</c>。返回迭代次数；未收敛返回 <c>-iterations</c>。
    /// </summary>
    public static int Solve(
        ReadOnlySpan<double> b,
        Span<double> x,
        SpanMultiply multiply,
        int maxIterations,
        double tolerance)
    {
        ArgumentNullException.ThrowIfNull(multiply);
        int n = b.Length;
        if (n == 0) return 0;
        if (x.Length < n) throw new ArgumentException("x 容量不足", nameof(x));

        var residual = new double[n];
        var p = new double[n];

        b.Slice(0, n).CopyTo(residual);
        // 初值按 0 处理：x=0 → r=b。
        for (int i = 0; i < n; i++) x[i] = 0;
        Array.Copy(residual, p, n);

        double rr = Dot(residual, residual);
        if (rr <= tolerance * tolerance) return 0;

        for (int iter = 0; iter < maxIterations; iter++)
        {
            double[] product = multiply(p);
            if (product.Length < n) throw new ArgumentException("A·p 结果容量不足");

            double pAp = Dot(p, product);
            if (Math.Abs(pAp) <= 1e-30) return -iter;

            double alpha = rr / pAp;
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * p[i];
                residual[i] -= alpha * product[i];
            }

            double rrNext = Dot(residual, residual);
            if (Math.Sqrt(rrNext) <= tolerance) return iter + 1;

            double beta = rrNext / rr;
            for (int i = 0; i < n; i++) p[i] = residual[i] + beta * p[i];
            rr = rrNext;
        }

        return -maxIterations;
    }

    private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        double sum = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) sum += a[i] * b[i];
        return sum;
    }
}
