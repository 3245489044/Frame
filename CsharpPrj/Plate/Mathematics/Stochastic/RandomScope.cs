namespace MathematicalAlgorithms.Stochastic;

/// <summary>
/// 命名随机作用域：把「根种子 + 名称路径」压成一个 32 位键，再派生独立随机流。
/// <para>语义契约：</para>
/// <list type="bullet">
///   <item>同一 <c>(根种子, 名称路径)</c> 在任何求值顺序、任何调用次数下恒等。</item>
///   <item><see cref="Child(string)"/> / <see cref="Child(int)"/> 逐级派生；名称是路径分量，
///   <c>Child("a").Child("b")</c> 与 <c>Child("a.b")</c> 不保证相同。</item>
///   <item><see cref="Stream"/> 的 <c>drawIndex</c> 用于同一作用域内的第 n 次独立抽取（默认 0）。</item>
/// </list>
/// </summary>
public readonly struct RandomScope
{
    private readonly uint _key;

    private RandomScope(uint key) => _key = key;

    public static RandomScope Root(int seed) => new(RandomHash.Mix((uint)seed));

    public static RandomScope Root(string seed) => new(RandomHash.Of(seed));

    public uint Key => _key;

    public RandomScope Child(string name) => new(RandomHash.Combine(_key, RandomHash.Of(name)));

    public RandomScope Child(int index) => new(RandomHash.Combine(_key, RandomHash.Of(index)));

    public RandomStream Stream(int drawIndex = 0) =>
        RandomStream.FromSeed(RandomHash.Combine(_key, RandomHash.Mix((uint)drawIndex)));

    public double NextDouble(string name) => Child(name).Stream().NextDouble();

    public double NextRange(string name, double min, double max) =>
        Child(name).Stream().NextRange(min, max);

    public int NextInt(string name, int minInclusive, int maxExclusive) =>
        Child(name).Stream().NextInt(minInclusive, maxExclusive);

    public bool NextBool(string name, double probability) =>
        Child(name).Stream().NextBool(probability);

    public double NextNormal(string name, double mean, double stdDev) =>
        Child(name).Stream().NextNormal(mean, stdDev);

    public int NextWeightedIndex(string name, ReadOnlySpan<double> weights) =>
        Child(name).Stream().NextWeightedIndex(weights);
}
