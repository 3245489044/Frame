namespace MathematicalAlgorithms.Core;

/// <summary>
/// 可递增的内容签名（FNV-1a 64 位）：把一串字段按序压成一个可比较的 <see cref="long"/>。
/// <para>用于「输入不变 ⇒ 复用上帧结果，输入变化 ⇒ 重建」的门控判据；纯整数、跨会话稳定
/// （字符串按码点混入，不依赖带随机种子的 <see cref="object.GetHashCode"/>）。</para>
/// <para>调用方负责字段覆盖：签名输入集必须 ⊇ 实际消费字段集，漏项会把「字段变了但画面没变」判绿。</para>
/// </summary>
public struct ContentSignature
{
    private const ulong OffsetBasis = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    private ulong _hash;

    /// <summary>签名链起点。</summary>
    public static ContentSignature Begin() => new() { _hash = OffsetBasis };

    public ContentSignature Mix(long value)
    {
        _hash = (_hash ^ (ulong)value) * Prime;
        return this;
    }

    public ContentSignature Mix(int value) => Mix((long)value);

    public ContentSignature Mix(uint value) => Mix((long)value);

    public ContentSignature Mix(bool value) => Mix(value ? 1L : 0L);

    /// <summary>浮点按位参与（同值同签名）。</summary>
    public ContentSignature Mix(float value) => Mix((long)BitConverter.SingleToInt32Bits(value));

    /// <summary>双精度按位参与（同值同签名）。</summary>
    public ContentSignature Mix(double value) => Mix(BitConverter.DoubleToInt64Bits(value));

    /// <summary>字符串按长度 + 码点混入；null 与空串可区分（null 混入哨兵）。</summary>
    public ContentSignature Mix(string? value)
    {
        if (value is null) return Mix(-1L);

        Mix(value.Length);
        for (int i = 0; i < value.Length; i++) Mix((long)value[i]);
        return this;
    }

    /// <summary>当前签名值。</summary>
    public readonly long Value => (long)_hash;
}
