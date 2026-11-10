namespace ContractFramework.Runtime;

/// <summary>
/// 判据计数量（分子/分母的**结构化**出口）。
/// <para>动机：失败现场常只剩一个整数（<c>degradations=151</c> / <c>cards=17</c>），
/// 无法回答「分母是多少 / 哪一类占多少」。本类型要求键显式命名，<see cref="Describe"/> 可复算。</para>
/// <para>语义约束：键 = 结构事实名（catalog/faces/placeholders…）；值 = 计数；缺键读 0 不伪造。</para>
/// </summary>
public sealed class JudgmentCounts
{
    private readonly SortedDictionary<string, int> _values;

    private JudgmentCounts(SortedDictionary<string, int> values) => _values = values;

    /// <summary>空计数（无键）。</summary>
    public static JudgmentCounts Empty { get; } = new(new SortedDictionary<string, int>(StringComparer.Ordinal));

    /// <summary>有序只读视图（键序固定 ⇒ 诊断可比）。</summary>
    public IReadOnlyDictionary<string, int> Values => _values;

    /// <summary>键数。</summary>
    public int Count => _values.Count;

    /// <summary>取计数（缺键 ⇒ 0）。</summary>
    public int this[string key] => _values.TryGetValue(key, out var value) ? value : 0;

    /// <summary>构造（空键跳过；键序固定）。</summary>
    public static JudgmentCounts Of(params (string Key, int Value)[] items)
    {
        var map = new SortedDictionary<string, int>(StringComparer.Ordinal);
        if (items is not null)
        {
            foreach (var (key, value) in items)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                map[key.Trim()] = value;
            }
        }

        return new JudgmentCounts(map);
    }

    /// <summary>增/改一个键（返回新实例，不改本实例）。</summary>
    public JudgmentCounts Add(string key, int value)
    {
        if (string.IsNullOrWhiteSpace(key)) return this;
        var map = new SortedDictionary<string, int>(_values, StringComparer.Ordinal) { [key.Trim()] = value };
        return new JudgmentCounts(map);
    }

    /// <summary>
    /// 合并（**后到覆盖同键**，不累加）：同一事实在多处出现时不得被双计；
    /// 需要累加的调用方须显式 <see cref="Add"/> 求和后传入。
    /// </summary>
    public JudgmentCounts Merge(JudgmentCounts? other)
    {
        if (other is null || other.Count == 0) return this;
        if (Count == 0) return other;

        var map = new SortedDictionary<string, int>(_values, StringComparer.Ordinal);
        foreach (var (key, value) in other._values) map[key] = value;
        return new JudgmentCounts(map);
    }

    /// <summary>单行稳定描述（键序固定；空 ⇒ <c>-</c>）。</summary>
    public string Describe()
        => _values.Count == 0
            ? "-"
            : string.Join(",", _values.Select(pair => pair.Key + "=" + pair.Value));
}
