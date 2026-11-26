namespace MathematicalAlgorithms.Stochastic;

/// <summary>
/// SplitMix32 确定性随机流：状态 32 位、每次抽取推进一个常数步。
/// <para>语义契约：</para>
/// <list type="bullet">
///   <item>同一 <see cref="FromSeed"/> 同序列；跨进程/跨会话恒定。</item>
///   <item><see cref="Fork(string)"/> / <see cref="Fork(int)"/> 派生独立子流，<b>不推进父流状态</b>。</item>
///   <item>只用整数与 IEEE754 基本运算（加/减/乘/除）；<see cref="NextNormal"/> 用 Irwin–Hall 近似，
///   不依赖 <see cref="System.Math.Log(double)"/> 等超越函数，保证 C# 与 TypeScript 逐位一致。</item>
/// </list>
/// </summary>
public sealed class RandomStream
{
    private const uint Step = 0x9E3779B9u;
    private const double UIntToDouble = 1.0 / 4294967296.0;

    private uint _state;

    private RandomStream(uint state) => _state = state;

    public static RandomStream FromSeed(uint seed) => new(seed);

    /// <summary>当前状态（快照/诊断用；抽取会推进它）。</summary>
    public uint State => _state;

    /// <summary>下一次 32 位无符号抽取（SplitMix32）。</summary>
    public uint NextUInt()
    {
        _state += Step;
        return RandomHash.Mix(_state);
    }

    /// <summary>[0,1) 均匀双精度。</summary>
    public double NextDouble() => NextUInt() * UIntToDouble;

    /// <summary>[min,max) 均匀双精度；<paramref name="max"/> 必须大于 <paramref name="min"/>。</summary>
    public double NextRange(double min, double max)
    {
        if (!(max > min))
        {
            throw new ArgumentOutOfRangeException(nameof(max), $"区间要求 max > min，收到 [{min}, {max})");
        }

        return min + (max - min) * NextDouble();
    }

    /// <summary>[minInclusive,maxExclusive) 无偏整数：32 位拒绝采样，跨度不得超过 <see cref="uint.MaxValue"/>。</summary>
    public int NextInt(int minInclusive, int maxExclusive)
    {
        var span = (long)maxExclusive - minInclusive;
        if (span <= 0 || span > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExclusive),
                $"区间要求 0 < max-min <= {uint.MaxValue}，收到 [{minInclusive}, {maxExclusive})");
        }

        var bound = (uint)span;
        var threshold = (0u - bound) % bound;
        while (true)
        {
            var draw = NextUInt();
            if (draw >= threshold)
            {
                return (int)((long)minInclusive + draw % bound);
            }
        }
    }

    /// <summary>以概率 <paramref name="probability"/> 返回 true；概率必须落在 [0,1]。</summary>
    public bool NextBool(double probability)
    {
        if (!(probability >= 0.0 && probability <= 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(probability), $"概率必须落在 [0,1]，收到 {probability}");
        }

        return NextDouble() < probability;
    }

    /// <summary>
    /// 近似正态（Irwin–Hall）：12 个 [0,1) 均匀量之和减 6，均值 0、方差 1。
    /// <para>只用加法/减法，跨语言逐位一致；不是精确 Box–Muller，但避免超越函数带来的平台差异。</para>
    /// </summary>
    public double NextNormal(double mean, double stdDev)
    {
        if (!(stdDev >= 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(stdDev), $"标准差必须 >= 0，收到 {stdDev}");
        }

        double sum = 0.0;
        for (var i = 0; i < 12; i++)
        {
            sum += NextDouble();
        }

        return mean + stdDev * (sum - 6.0);
    }

    /// <summary>按权重抽取下标：权重必须有限且 >= 0，总和必须 > 0；零权重不会被选中。</summary>
    public int NextWeightedIndex(ReadOnlySpan<double> weights)
    {
        if (weights.Length == 0)
        {
            throw new ArgumentException("权重不能为空", nameof(weights));
        }

        double total = 0.0;
        var lastPositive = -1;
        for (var i = 0; i < weights.Length; i++)
        {
            var weight = weights[i];
            if (!double.IsFinite(weight) || weight < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(weights),
                    $"权重必须是有限非负数，下标 {i} 收到 {weight}");
            }

            if (weight > 0.0)
            {
                lastPositive = i;
            }

            total += weight;
        }

        if (!(total > 0.0))
        {
            throw new ArgumentException("权重总和必须大于 0", nameof(weights));
        }

        var roll = NextDouble() * total;
        for (var i = 0; i < weights.Length; i++)
        {
            roll -= weights[i];
            if (roll < 0.0)
            {
                return i;
            }
        }

        // 浮点累减的尾项兜底：返回最后一个正权重下标。
        return lastPositive;
    }

    /// <summary>按名称派生独立子流；父流状态不前进。</summary>
    public RandomStream Fork(string name) =>
        new(RandomHash.Combine(RandomHash.Mix(_state), RandomHash.Of(name)));

    /// <summary>按序号派生独立子流；父流状态不前进。</summary>
    public RandomStream Fork(int index) =>
        new(RandomHash.Combine(RandomHash.Mix(_state), RandomHash.Of(index)));
}
