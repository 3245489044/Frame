using MathematicalAlgorithms.Stochastic;
using Plate.ComputeCore;

namespace Usharp.Compute;

/// <summary>
/// 把 Mathematics 的命名作用域随机框架绑定到计算内核端口。
/// <para>同一 <c>(根种子, scope)</c> 恒等、与调用顺序无关；scope 由 <c>.ushar</c> 显式声明
/// （如 <c>"impact.12.speed"</c>），不做隐式调用栈派生。</para>
/// </summary>
public sealed class StochasticComputePort : IComputeStochasticPort
{
    private readonly RandomScope _root;

    public StochasticComputePort(int seed) => _root = RandomScope.Root(seed);

    public StochasticComputePort(string seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        _root = RandomScope.Root(seed);
    }

    public long NextLong(string scope, long minInclusive, long maxExclusive)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var span = maxExclusive - minInclusive;
        if (span <= 0 || span > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExclusive),
                $"区间要求 0 < max-min <= {int.MaxValue}，收到 [{minInclusive}, {maxExclusive})");
        }

        var offset = _root.Child(scope).Stream().NextInt(0, (int)span);
        return minInclusive + offset;
    }

    public decimal NextDecimal(string scope, decimal minInclusive, decimal maxInclusive)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (maxInclusive <= minInclusive)
        {
            throw new ArgumentOutOfRangeException(nameof(maxInclusive),
                $"区间要求 max > min，收到 [{minInclusive}, {maxInclusive}]");
        }

        var unit = (decimal)_root.Child(scope).Stream().NextDouble();
        return minInclusive + (maxInclusive - minInclusive) * unit;
    }

    public bool NextBool(string scope, decimal probability)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return _root.Child(scope).Stream().NextBool((double)probability);
    }

    public decimal NextNormal(string scope, decimal mean, decimal stdDev)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (stdDev < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(stdDev), $"标准差必须 >= 0，收到 {stdDev}");
        }

        // Irwin–Hall 的 12 次均匀和（均值 0、方差 1），只依赖基本运算。
        var unit = (decimal)_root.Child(scope).Stream().NextNormal(0.0, 1.0);
        return mean + stdDev * unit;
    }
}
