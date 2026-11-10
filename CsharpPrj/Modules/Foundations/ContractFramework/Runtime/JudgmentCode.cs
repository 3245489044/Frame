namespace ContractFramework.Runtime;

/// <summary>
/// 受控原因码（判据出口的唯一语言）。
/// <para>约束：非空、去首尾空白；<see cref="JudgmentFact.Fail"/>/<see cref="JudgmentFact.Pending"/>
/// 必须带非空码（空码 ⇒ 判据不可判定，禁止以「无原因」充当结论）。</para>
/// <para>具体词表由领域登记（框架只发码类型，不定义领域词）。</para>
/// </summary>
public readonly record struct JudgmentCode
{
    private readonly string? _value;

    private JudgmentCode(string value) => _value = value;

    /// <summary>码值（默认构造 ⇒ 空串）。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为空码。</summary>
    public bool IsEmpty => Value.Length == 0;

    /// <summary>空码（仅作占位；不得用于 Fail/Pending）。</summary>
    public static JudgmentCode Empty => default;

    /// <summary>宽容解析（null/空白 ⇒ <see cref="Empty"/>；永不抛）。</summary>
    public static JudgmentCode Parse(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Length == 0 ? Empty : new JudgmentCode(text);
    }

    /// <summary>诊断文本（空码 ⇒ <c>-</c>，不伪造原因）。</summary>
    public override string ToString() => IsEmpty ? "-" : Value;
}
