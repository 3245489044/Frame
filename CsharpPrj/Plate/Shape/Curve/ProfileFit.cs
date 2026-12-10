namespace PlateShape.Curve;

/// <summary>
/// 剖面反解（L1）：给一条**目状轮廓**（目标采样点），反求 n 个控制站的纵坐标。
/// <para>
/// 为什么需要它：此前的流程是「人给控制点 → 生成形状」，而形状的真源是一张 2D 立绘。
/// 中间缺一步求解，于是每个部件都靠试参，改一处坏一处。这里补的就是这一步：
/// 把「像不像」变成「残差多少毫米」。
/// </para>
/// <para>
/// 数学：三次样条对站点纵坐标是**线性泛函**（弯矩由三对角系统线性解出，求值再线性组合），
/// 所以可以直接构造基矩阵 Φ<sub>kj</sub> = 「第 j 站取 1、其余取 0」时曲线在 t<sub>k</sub> 的值，
/// 然后解带二阶差分惩罚的最小二乘：
/// <code>
/// min ‖Φc − v‖² + λ·(trace(ΦᵀΦ)/n)·‖Dc‖²    s.t.  c ≥ lowerBound
/// </code>
/// λ 是**相对权重**（内部按 ΦᵀΦ 的迹归一），所以同一个 λ 对不同部件含义一致，不用逐件调。
/// </para>
/// <para>
/// 约束用活动集法：解出来若有站点压到下界，就把它钉在下界、从自由集里移除、重解，最多 n 轮。
/// 不做「解完再硬夹」——那会把相邻段的曲率顶出鼓包。
/// </para>
/// </summary>
public static class ProfileFit
{
    public sealed class FitResult
    {
        public double[] Sites { get; init; } = Array.Empty<double>();
        public double[] Residuals { get; init; } = Array.Empty<double>();
        public double Rms { get; init; }
        public double MaxAbsResidual { get; init; }
        public int ClampedSites { get; init; }
        public int FreeSites { get; init; }
        public double LambdaEffective { get; init; }
    }

    public static FitResult Fit(
        ReadOnlySpan<double> siteT,
        ReadOnlySpan<double> targetT,
        ReadOnlySpan<double> targetV,
        double lambda,
        double lowerBound,
        int maxIterations)
    {
        int n = siteT.Length;
        int m = targetT.Length;
        if (n < 2)
        {
            throw new ArgumentException("站点至少 2 个");
        }

        if (m < 2 || targetV.Length < m)
        {
            throw new ArgumentException("目标点至少 2 个，且目标值数量必须与目标点一致");
        }

        for (int i = 1; i < n; i++)
        {
            if (siteT[i] <= siteT[i - 1])
            {
                throw new ArgumentException("站点参数必须严格递增");
            }
        }

        if (lambda < 0 || double.IsNaN(lambda))
        {
            throw new ArgumentException("lambda 必须是非负数");
        }

        // ── 基矩阵 ────────────────────────────────────────────────
        var basis = new double[m, n];
        var unit = new double[n];
        for (int j = 0; j < n; j++)
        {
            Array.Clear(unit);
            unit[j] = 1;
            var slopes = NaturalCubicSpline.SecondDerivatives(siteT, unit, ReadOnlySpan<double>.Empty);
            for (int k = 0; k < m; k++)
            {
                basis[k, j] = NaturalCubicSpline.Evaluate(siteT, unit, slopes, targetT[k]);
            }
        }

        // ── 正规方程 A c = b ──────────────────────────────────────
        var a = new double[n, n];
        var b = new double[n];
        double trace = 0;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                double sum = 0;
                for (int k = 0; k < m; k++)
                {
                    sum += basis[k, i] * basis[k, j];
                }

                a[i, j] = sum;
            }

            double rhs = 0;
            for (int k = 0; k < m; k++)
            {
                rhs += basis[k, i] * targetV[k];
            }

            b[i] = rhs;
            trace += a[i, i];
        }

        // 二阶差分惩罚：D 每行 [1, -2, 1]，DᵀD 累加进 A
        double lambdaScale = n > 0 ? lambda * (trace / n) : lambda;
        if (n >= 3 && lambdaScale > 0)
        {
            var row = new double[n];
            for (int r = 0; r < n - 2; r++)
            {
                Array.Clear(row);
                row[r] = 1;
                row[r + 1] = -2;
                row[r + 2] = 1;
                for (int i = 0; i < n; i++)
                {
                    if (row[i] == 0)
                    {
                        continue;
                    }

                    for (int j = 0; j < n; j++)
                    {
                        a[i, j] += lambdaScale * row[i] * row[j];
                    }
                }
            }
        }

        // ── 活动集迭代 ────────────────────────────────────────────
        var sites = new double[n];
        var free = new bool[n];
        Array.Fill(free, true);
        int clamped = 0;
        int iterations = Math.Clamp(maxIterations, 1, n + 2);

        for (int iter = 0; iter < iterations; iter++)
        {
            var solution = SolveWithFixed(a, b, sites, free, n, lowerBound, clamped > 0);
            Array.Copy(solution, sites, n);

            int worst = -1;
            double worstValue = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (free[i] && sites[i] < lowerBound - 1e-12 && sites[i] < worstValue)
                {
                    worst = i;
                    worstValue = sites[i];
                }
            }

            if (worst < 0)
            {
                break;
            }

            free[worst] = false;
            sites[worst] = lowerBound;
            clamped++;
        }

        // ── 残差 ─────────────────────────────────────────────────
        var residuals = new double[m];
        double sumSquares = 0;
        double maxAbs = 0;
        for (int k = 0; k < m; k++)
        {
            double y = 0;
            for (int j = 0; j < n; j++)
            {
                y += basis[k, j] * sites[j];
            }

            double r = y - targetV[k];
            residuals[k] = r;
            sumSquares += r * r;
            maxAbs = Math.Max(maxAbs, Math.Abs(r));
        }

        int freeCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (free[i])
            {
                freeCount++;
            }
        }

        return new FitResult
        {
            Sites = sites,
            Residuals = residuals,
            Rms = Math.Sqrt(sumSquares / m),
            MaxAbsResidual = maxAbs,
            ClampedSites = clamped,
            FreeSites = freeCount,
            LambdaEffective = lambdaScale,
        };
    }

    /// <summary>解自由变量子集上的 A c = b；被钉住的变量并入右端项。</summary>
    private static double[] SolveWithFixed(
        double[,] a,
        double[] b,
        double[] fixedValues,
        bool[] free,
        int n,
        double lowerBound,
        bool hasFixed)
    {
        var result = new double[n];

        var index = new int[n];
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            if (free[i])
            {
                index[count++] = i;
            }
        }

        if (count == 0)
        {
            for (int i = 0; i < n; i++)
            {
                result[i] = hasFixed || !free[i] ? lowerBound : 0;
            }

            return result;
        }

        var reduced = new double[count, count];
        var rhs = new double[count];
        for (int ii = 0; ii < count; ii++)
        {
            int i = index[ii];
            double sum = b[i];
            for (int j = 0; j < n; j++)
            {
                if (!free[j])
                {
                    sum -= a[i, j] * fixedValues[j];
                }
            }

            rhs[ii] = sum;
            for (int jj = 0; jj < count; jj++)
            {
                reduced[ii, jj] = a[i, index[jj]];
            }
        }

        var solved = GaussianSolve(reduced, rhs, count);
        for (int ii = 0; ii < count; ii++)
        {
            result[index[ii]] = solved[ii];
        }

        for (int i = 0; i < n; i++)
        {
            if (!free[i])
            {
                result[i] = fixedValues[i];
            }
        }

        return result;
    }

    /// <summary>部分主元高斯消元（n ≤ 16，规模固定，不做分解缓存）。</summary>
    private static double[] GaussianSolve(double[,] a, double[] b, int n)
    {
        var matrix = (double[,])a.Clone();
        var rhs = (double[])b.Clone();

        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < n; r++)
            {
                if (Math.Abs(matrix[r, col]) > Math.Abs(matrix[pivot, col]))
                {
                    pivot = r;
                }
            }

            if (Math.Abs(matrix[pivot, col]) < 1e-14)
            {
                throw new InvalidOperationException("反解矩阵奇异：目标点不足以确定站点（增加目标点或减少站点）");
            }

            if (pivot != col)
            {
                for (int c = 0; c < n; c++)
                {
                    (matrix[col, c], matrix[pivot, c]) = (matrix[pivot, c], matrix[col, c]);
                }

                (rhs[col], rhs[pivot]) = (rhs[pivot], rhs[col]);
            }

            double d = matrix[col, col];
            for (int r = col + 1; r < n; r++)
            {
                double factor = matrix[r, col] / d;
                if (factor == 0)
                {
                    continue;
                }

                for (int c = col; c < n; c++)
                {
                    matrix[r, c] -= factor * matrix[col, c];
                }

                rhs[r] -= factor * rhs[col];
            }
        }

        var x = new double[n];
        for (int r = n - 1; r >= 0; r--)
        {
            double sum = rhs[r];
            for (int c = r + 1; c < n; c++)
            {
                sum -= matrix[r, c] * x[c];
            }

            x[r] = sum / matrix[r, r];
        }

        return x;
    }
}
