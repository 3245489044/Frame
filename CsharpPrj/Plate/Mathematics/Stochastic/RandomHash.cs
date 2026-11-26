namespace MathematicalAlgorithms.Stochastic;

/// <summary>
/// 稳定 32 位哈希：随机数框架的唯一混合原语。
/// <para>纯整数运算、与进程/会话无关；字符串按 UTF-16 code unit 混入，
/// 与 TypeScript 侧 <c>charCodeAt</c> 同口径，保证跨语言逐位一致。</para>
/// <para>禁用 <see cref="string.GetHashCode()"/> / <see cref="System.HashCode"/>（后者带随机种子，不能跨会话比较）。</para>
/// </summary>
public static class RandomHash
{
    private const uint FnvOffsetBasis = 2166136261u;
    private const uint FnvPrime = 16777619u;

    /// <summary>fmix32 终混（SplitMix32 的 finalizer）：输入任意 32 位值，输出雪崩后的 32 位值。</summary>
    public static uint Mix(uint value)
    {
        value ^= value >> 16;
        value *= 0x21F0AAADu;
        value ^= value >> 15;
        value *= 0x735A2D97u;
        value ^= value >> 15;
        return value;
    }

    /// <summary>把两个 32 位量压成一个：<c>Mix(hash ^ Mix(value))</c>。</summary>
    public static uint Combine(uint hash, uint value) => Mix(hash ^ Mix(value));

    public static uint Of(int value) => Mix((uint)value);

    /// <summary>64 位整数按低/高 32 位两次混入；同一输入跨进程恒定。</summary>
    public static uint Of(long value) =>
        Combine(Of((int)(value & 0xFFFFFFFFL)), (uint)((ulong)value >> 32));

    public static uint Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Of(text.AsSpan());
    }

    /// <summary>FNV-1a 32（逐 UTF-16 code unit），最后再过一次 <see cref="Mix"/>。</summary>
    public static uint Of(ReadOnlySpan<char> text)
    {
        uint hash = FnvOffsetBasis;
        foreach (var c in text)
        {
            hash = (hash ^ c) * FnvPrime;
        }

        return Mix(hash);
    }
}
