namespace ContractFramework.Tokens;

using System.Globalization;
using System.Text;

/// <summary>
/// 输入令牌写入器（唯一实现）：把「影响输出的全部输入」按固定段序写成可比对文本。
/// <para>为什么必须单源：像素指纹、合成门键、缓存键各自的字段表一旦分散，漏项就是静默的
/// （改了输入但令牌相等 ⇒ 交付判「未变化」）。本类型只提供写入原语，字段由调用方声明；
/// 写入规则统一后，任一份字段表的漏项都能通过文本 diff 复算。</para>
/// <para>编码纪律（负对照成立的前提）：</para>
/// <list type="bullet">
/// <item><see cref="Text"/> 写「长度 + ':' + 内容 + '|'」，不同字段的文本永不互相吞并（未写 = <c>\0</c>）。</item>
/// <item>数值一律 <see cref="CultureInfo.InvariantCulture"/>；浮点固定 3 位小数（与既有指纹逐字节一致）。</item>
/// <item>字段之间只经本类型写入，禁调用方自行 <c>Append</c> 分隔符（会绕过分隔纪律）。</item>
/// </list>
/// </summary>
public sealed class InputTokenWriter
{
    private readonly StringBuilder _builder;

    /// <param name="capacity">预估容量（仅为减少扩容；不影响输出）。</param>
    public InputTokenWriter(int capacity = 256)
        => _builder = new StringBuilder(capacity > 0 ? capacity : 256);

    /// <summary>已写入字符数（诊断口径；不参与令牌语义）。</summary>
    public int Length => _builder.Length;

    /// <summary>写文本段（长度前缀；<c>null</c> 与空串可区分）。</summary>
    /// <param name="value">文本值。</param>
    public InputTokenWriter Text(string? value)
    {
        // 长度前缀：null 写成长度 1 的 \0，空串写成长度 0；二者不混淆。
        var text = value ?? "\0";
        _builder.Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text).Append('|');
        return this;
    }

    /// <summary>写整数段。</summary>
    /// <param name="value">整数。</param>
    public InputTokenWriter Int(int value) => Raw(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>写布尔段（<c>1</c> / <c>0</c>）。</summary>
    /// <param name="value">布尔值。</param>
    public InputTokenWriter Bool(bool value) => Raw(value ? "1" : "0");

    /// <summary>写浮点段（固定 3 位小数；与既有像素指纹编码一致）。</summary>
    /// <param name="value">浮点值。</param>
    public InputTokenWriter Double(double value) => Raw(value.ToString("F3", CultureInfo.InvariantCulture));

    /// <summary>令牌文本（唯一读出点）。</summary>
    public override string ToString() => _builder.ToString();

    private InputTokenWriter Raw(string text)
    {
        _builder.Append(text).Append('|');
        return this;
    }
}
