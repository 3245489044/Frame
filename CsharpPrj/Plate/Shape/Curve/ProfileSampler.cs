namespace PlateShape.Curve;

/// <summary>
/// 剖面采样：把「一组控制点（首列是参数 t，其余列是通道）」变成「等参数位置的采样行」。
/// <para>
/// 这是烘焙端 <c>bake/profileFormula.ts</c> 的 C# 对应物，也是 Shape 内核的第一个可验证算子：
/// 同一份输入，两种模式（单调 / C2 样条）给出不同质量的曲线。
/// </para>
/// <para>
/// 为什么通道是"多列"而不是单条标量：脸与躯干的剖面本来就有 4 列（轴线偏移 + 半宽 + 半深），
/// 每个通道必须共用一条参数轴独立插值，否则横向宽度与前后厚度会互相串味。
/// </para>
/// </summary>
public static class ProfileSampler
{
    /// <summary>单调三次（保单调、C1）。与烘焙端 TS 逐位一致，用于迁移期对照。</summary>
    public const int ModeMonotone = 0;

    /// <summary>三次样条（C2，曲率连续）。允许局部极值，代价是可能过冲（由下界钳制兜住）。</summary>
    public const int ModeSpline = 1;

    public static bool IsKnownMode(int mode) => mode is ModeMonotone or ModeSpline;

    /// <summary>采样；失败抛异常，由宿主统一转成错误码。</summary>
    public static Result Sample(
        int mode,
        int columns,
        int rows,
        int samples,
        double lowerBound,
        ReadOnlySpan<double> input)
    {
        if (!IsKnownMode(mode))
        {
            throw new ArgumentException($"未知采样模式 {mode}");
        }

        if (columns < 2)
        {
            throw new ArgumentException("columns 至少为 2（首列是参数 t）");
        }

        if (rows < 2)
        {
            throw new ArgumentException("rows 至少为 2");
        }

        if (samples < 2)
        {
            throw new ArgumentException("samples 至少为 2");
        }

        if (input.Length < rows * columns)
        {
            throw new ArgumentException("输入长度不足 rows*columns");
        }

        var ts = new double[rows];
        for (int r = 0; r < rows; r++)
        {
            ts[r] = input[r * columns];
        }

        for (int r = 1; r < rows; r++)
        {
            if (ts[r] <= ts[r - 1])
            {
                throw new ArgumentException("参数列必须严格递增");
            }
        }

        var data = new double[samples * columns];
        int clamped = 0;
        var channel = new double[rows];
        for (int c = 1; c < columns; c++)
        {
            for (int r = 0; r < rows; r++)
            {
                channel[r] = input[(r * columns) + c];
            }

            double[] sampled;
            if (mode == ModeMonotone)
            {
                sampled = MonotoneCubic.Sample(ts, channel, samples);
            }
            else
            {
                sampled = NaturalCubicSpline.Sample(ts, channel, samples, lowerBound, default, out int hit);
                clamped += hit;
            }

            for (int s = 0; s < samples; s++)
            {
                data[(s * columns) + c] = sampled[s];
            }
        }

        // 首列输出采样参数位置（参数是线性的，不参与插值）
        double t0 = ts[0];
        double t1 = ts[rows - 1];
        for (int s = 0; s < samples; s++)
        {
            data[s * columns] = t0 + ((t1 - t0) * s) / (samples - 1);
        }

        return new Result(samples, columns, clamped, data);
    }

    /// <summary>采样结果（行优先，列数 = 输入通道数）。</summary>
    public readonly record struct Result(int Rows, int Columns, int Clamped, double[] Data);
}
