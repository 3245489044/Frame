namespace PlateShape.Curve;

/// <summary>
/// 单调三次插值（Fritsch–Carlson / PCHIP）—— 与烘焙端 TypeScript 的 <c>sampleMonotone</c> **逐位同构**。
/// <para>
/// 为什么要在 C# 里再写一份：这不是"第二套实现"，而是**迁移期的一致性锚点**。P0 的验收标准是
/// 「C# 与 TS 采样同一份剖面点，输出逐位相同」；只要这条成立，就意味着跨界协议（浮点布局、
/// 采样位置、循环顺序）没有偷偷改变语义，后续把求值整体迁到 C# 时才有可对比的基线。
/// </para>
/// <para>
/// 数值纪律：运算顺序与 TS 版本严格一致（不做代数化简、不提前合并常数），否则最后一位会分叉。
/// </para>
/// </summary>
public static class MonotoneCubic
{
    /// <summary>按等参数位置采样：<c>samples</c> 个点覆盖 [ts[0], ts[n-1]]，两端取到。</summary>
    public static double[] Sample(ReadOnlySpan<double> ts, ReadOnlySpan<double> values, int samples)
    {
        int n = ts.Length;
        if (n == 0 || values.Length < n || samples <= 0)
        {
            return Array.Empty<double>();
        }

        if (n == 1)
        {
            var single = new double[samples];
            for (int s = 0; s < samples; s++)
            {
                single[s] = values[0];
            }

            return single;
        }

        // 一阶差商
        var deltas = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            double h = ts[i + 1] - ts[i];
            deltas[i] = (values[i + 1] - values[i]) / h;
        }

        // 站点斜率：内部用调和均值，两端取相邻差商
        var slopes = new double[n];
        slopes[0] = deltas[0];
        for (int i = 1; i < n - 1; i++)
        {
            double a = deltas[i - 1];
            double b = deltas[i];
            slopes[i] = a * b <= 0 ? 0 : (2 * a * b) / (a + b);
        }

        slopes[n - 1] = deltas[n - 2];

        // 限幅（Fritsch–Carlson）：保证每段单调，避免控制点写得温和也冲出鼓包
        for (int i = 0; i < n - 1; i++)
        {
            if (deltas[i] == 0)
            {
                slopes[i] = 0;
                slopes[i + 1] = 0;
                continue;
            }

            double alpha = slopes[i] / deltas[i];
            double beta = slopes[i + 1] / deltas[i];
            double square = alpha * alpha + beta * beta;
            if (square > 9)
            {
                double tau = 3 / Math.Sqrt(square);
                slopes[i] = tau * alpha * deltas[i];
                slopes[i + 1] = tau * beta * deltas[i];
            }
        }

        double t0 = ts[0];
        double t1 = ts[n - 1];
        var output = new double[samples];
        int seg = 0;
        for (int s = 0; s < samples; s++)
        {
            double t = samples == 1 ? t0 : t0 + ((t1 - t0) * s) / (samples - 1);
            while (seg < n - 2 && t > ts[seg + 1])
            {
                seg++;
            }

            double h = ts[seg + 1] - ts[seg];
            double u = h == 0 ? 0 : (t - ts[seg]) / h;
            double u2 = u * u;
            double u3 = u2 * u;
            double h00 = 2 * u3 - 3 * u2 + 1;
            double h10 = u3 - 2 * u2 + u;
            double h01 = -2 * u3 + 3 * u2;
            double h11 = u3 - u2;
            output[s] = (h00 * values[seg]) + (h10 * h * slopes[seg]) + (h01 * values[seg + 1]) + (h11 * h * slopes[seg + 1]);
        }

        return output;
    }
}
