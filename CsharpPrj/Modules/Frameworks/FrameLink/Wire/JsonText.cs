#nullable enable

using System.Text;

namespace Modules.Frameworks.FrameLink.Wire;

/// <summary>
/// JSON 字符串转义（控制面线格式的唯一实现）：<c>\ " \n \r \t \b \f</c> 与 &lt;0x20 的
/// <c>\uXXXX</c>；其余字符原样输出（含非 ASCII，依赖 UTF-8 传输）。
/// <para>本类不负责引号：调用方自己拼 <c>"</c>，避免「加了引号又被再加一次」的两种写法。</para>
/// </summary>
public static class JsonText
{
    /// <summary>转义文本（null/空 ⇒ 空串）。</summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var builder = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }
}
