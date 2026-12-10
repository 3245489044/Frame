namespace PlateShape.Curve;

/// <summary>
/// 三次样条（C2：位置、一阶、二阶全连续）。
/// <para>
/// 与 <see cref="MonotoneCubic"/> 的取舍：PCHIP 保单调但二阶导在每个站点跳变，用在脸上就是
/// 「颌线一节一节」——实测 9 站里有 7 处曲率跳变，最坏 30 倍。C2 样条没有这个问题，
/// 代价是可能过冲（半径冲出控制点包络，甚至变负）。
/// </para>
/// <para>
/// 因此采样时带 <c>lowerBound</c> 钳制：过冲一旦压下界就夹住，并把被夹点数回报给调用方——
/// 形状退化必须显式可见，不能悄悄产出自交几何。
/// </para>
/// </summary>
public static class NaturalCubicSpline
{
    /// <summary>
    /// 采样一条三次样条。
    /// <paramref name="endSlopes"/> 为空时用自然边界（两端二阶导为 0）；给两条切线则用夹持边界
    /// （适合"母线两端还要继续延伸"的场景，如裙腰接腰带）。
    /// </summary>
    public static double[] Sample(
        ReadOnlySpan<double> ts,
        ReadOnlySpan<double> values,
        int samples,
        double lowerBound,
        ReadOnlySpan<double> endSlopes,
        out int clamped)
    {
        clamped = 0;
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
                single[s] = Clamp(values[0], lowerBound, ref clamped);
            }

            return single;
        }

        if (n == 2)
        {
            var line = new double[samples];
            double span = ts[1] - ts[0];
            for (int s = 0; s < samples; s++)
            {
                double t = samples == 1 ? ts[0] : ts[0] + (span * s) / (samples - 1);
                double u = span == 0 ? 0 : (t - ts[0]) / span;
                line[s] = Clamp(values[0] + ((values[1] - values[0]) * u), lowerBound, ref clamped);
            }

            return line;
        }

        var h = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            h[i] = ts[i + 1] - ts[i];
            if (h[i] <= 0)
            {
                throw new ArgumentException("ts 必须严格递增");
            }
        }

        var m = new double[n];
        if (endSlopes.Length >= 2)
        {
            SolveClamped(ts, values, h, endSlopes[0], endSlopes[1], m);
        }
        else
        {
            SolveNatural(values, h, m);
        }

        return Emit(ts, values, h, m, samples, lowerBound, ref clamped);
    }

    /// <summary>自然边界：M0 = Mn-1 = 0，解内部 n-2 个未知量。</summary>
    private static void SolveNatural(ReadOnlySpan<double> values, ReadOnlySpan<double> h, double[] m)
    {
        int n = values.Length;
        int count = n - 2;
        var lower = new double[count];
        var diag = new double[count];
        var upper = new double[count];
        var right = new double[count];

        for (int i = 1; i <= n - 2; i++)
        {
            lower[i - 1] = h[i - 1];
            diag[i - 1] = 2 * (h[i - 1] + h[i]);
            upper[i - 1] = h[i];
            right[i - 1] = 6 * (((values[i + 1] - values[i]) / h[i]) - ((values[i] - values[i - 1]) / h[i - 1]));
        }

        var solved = Thomas(lower, diag, upper, right);
        for (int i = 0; i < count; i++)
        {
            m[i + 1] = solved[i];
        }

        m[0] = 0;
        m[n - 1] = 0;
    }

    /// <summary>夹持边界：两端各给一条一阶导方程，解全部 n 个未知量。</summary>
    private static void SolveClamped(
        ReadOnlySpan<double> ts,
        ReadOnlySpan<double> values,
        ReadOnlySpan<double> h,
        double startSlope,
        double endSlope,
        double[] m)
    {
        int n = ts.Length;
        var lower = new double[n];
        var diag = new double[n];
        var upper = new double[n];
        var right = new double[n];

        diag[0] = 2 * h[0];
        upper[0] = h[0];
        right[0] = 6 * (((values[1] - values[0]) / h[0]) - startSlope);

        for (int i = 1; i < n - 1; i++)
        {
            lower[i] = h[i - 1];
            diag[i] = 2 * (h[i - 1] + h[i]);
            upper[i] = h[i];
            right[i] = 6 * (((values[i + 1] - values[i]) / h[i]) - ((values[i] - values[i - 1]) / h[i - 1]));
        }

        lower[n - 1] = h[n - 2];
        diag[n - 1] = 2 * h[n - 2];
        right[n - 1] = 6 * (endSlope - ((values[n - 1] - values[n - 2]) / h[n - 2]));

        var solved = Thomas(lower, diag, upper, right);
        for (int i = 0; i < n; i++)
        {
            m[i] = solved[i];
        }
    }

    private static double[] Thomas(
        ReadOnlySpan<double> lower,
        ReadOnlySpan<double> diag,
        ReadOnlySpan<double> upper,
        ReadOnlySpan<double> right)
    {
        int count = diag.Length;
        var cPrime = new double[count];
        var dPrime = new double[count];

        double pivot = diag[0];
        if (Math.Abs(pivot) < 1e-15)
        {
            throw new InvalidOperationException("三对角主元为 0：控制点参数必须严格递增");
        }

        cPrime[0] = count > 1 ? upper[0] / pivot : 0;
        dPrime[0] = right[0] / pivot;
        for (int i = 1; i < count; i++)
        {
            pivot = diag[i] - (lower[i] * cPrime[i - 1]);
            if (Math.Abs(pivot) < 1e-15)
            {
                throw new InvalidOperationException("三对角主元为 0：控制点参数必须严格递增");
            }

            cPrime[i] = i < count - 1 ? upper[i] / pivot : 0;
            dPrime[i] = (right[i] - (lower[i] * dPrime[i - 1])) / pivot;
        }

        var result = new double[count];
        result[count - 1] = dPrime[count - 1];
        for (int i = count - 2; i >= 0; i--)
        {
            result[i] = dPrime[i] - (cPrime[i] * result[i + 1]);
        }

        return result;
    }

    /// <summary>
    /// 求站点二阶导（弯矩）。暴露出来是为了**反解**：样条对站点纵坐标是线性泛函，
    /// 反求控制点时需要「单位响应」，光有等参数采样算不出来。
    /// </summary>
    public static double[] SecondDerivatives(
        ReadOnlySpan<double> ts,
        ReadOnlySpan<double> values,
        ReadOnlySpan<double> endSlopes)
    {
        int n = ts.Length;
        if (n == 0 || values.Length < n)
        {
            return Array.Empty<double>();
        }

        if (n == 1)
        {
            return new double[1];
        }

        var h = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            h[i] = ts[i + 1] - ts[i];
            if (h[i] <= 0)
            {
                throw new ArgumentException("ts 必须严格递增");
            }
        }

        if (n == 2)
        {
            return new double[2];
        }

        var m = new double[n];
        if (endSlopes.Length >= 2)
        {
            SolveClamped(ts, values, h, endSlopes[0], endSlopes[1], m);
        }
        else
        {
            SolveNatural(values, h, m);
        }

        return m;
    }

    /// <summary>
    /// 在任意参数 t 处求值（超出站点范围按端点外推为常数段边界值）。
    /// 与 <see cref="Sample"/> 共用同一组弯矩，保证「等参数采样」与「逐点求值」结果一致。
    /// </summary>
    public static double Evaluate(
        ReadOnlySpan<double> ts,
        ReadOnlySpan<double> values,
        ReadOnlySpan<double> secondDerivatives,
        double t)
    {
        int n = ts.Length;
        if (n == 0)
        {
            return 0;
        }

        if (n == 1)
        {
            return values[0];
        }

        if (t <= ts[0])
        {
            return values[0];
        }

        if (t >= ts[n - 1])
        {
            return values[n - 1];
        }

        int seg = 0;
        while (seg < n - 2 && t > ts[seg + 1])
        {
            seg++;
        }

        double hi = ts[seg + 1] - ts[seg];
        double dx = t - ts[seg];
        double m0 = secondDerivatives[seg];
        double m1 = secondDerivatives[seg + 1];
        double b = ((values[seg + 1] - values[seg]) / hi) - ((hi * ((2 * m0) + m1)) / 6);
        double c = m0 / 2;
        double d = (m1 - m0) / (6 * hi);
        return values[seg] + (b * dx) + (c * dx * dx) + (d * dx * dx * dx);
    }

    private static double[] Emit(
        ReadOnlySpan<double> ts,
        ReadOnlySpan<double> values,
        ReadOnlySpan<double> h,
        ReadOnlySpan<double> m,
        int samples,
        double lowerBound,
        ref int clamped)
    {
        int n = ts.Length;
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

            double hi = h[seg];
            double dx = t - ts[seg];
            double b = ((values[seg + 1] - values[seg]) / hi) - ((hi * ((2 * m[seg]) + m[seg + 1])) / 6);
            double c = m[seg] / 2;
            double d = (m[seg + 1] - m[seg]) / (6 * hi);
            double y = values[seg] + (b * dx) + (c * dx * dx) + (d * dx * dx * dx);
            output[s] = Clamp(y, lowerBound, ref clamped);
        }

        return output;
    }

    private static double Clamp(double value, double lowerBound, ref int clamped)
    {
        if (double.IsNaN(lowerBound) || value >= lowerBound)
        {
            return value;
        }

        clamped++;
        return lowerBound;
    }
}
