#nullable enable

using System.Net;
using System.Text;

namespace UiBackend.Html;

/// <summary>
/// 整篇单文本框控件：一份 canonical 文档（文档头 + 块头 + facet 头 + 正文）装进一个原生 <c>textarea</c>。
/// <para>纪律：不写状态、不取数；块头/facet 头是语法（用户改了由内核解析拒绝），正文才是可改区。</para>
/// <para>桥采集键 = <c>data-edit-surface-text</c>（唯一命中点，禁第二控件同键）。</para>
/// </summary>
public static class EditSurfaceTextarea
{
    /// <summary>渲染整篇文本框（内容必须 HTML 编码；换行交给 textarea 原生行为）。</summary>
    public static string Render(string text, string digest, int rows = 24, string cssClass = "edit-surface-text")
    {
        var sb = new StringBuilder();
        sb.Append("<textarea class=\"").Append(WebUtility.HtmlEncode(cssClass)).Append('"');
        sb.Append(" data-edit-surface-text=\"1\"");
        sb.Append(" data-digest=\"").Append(WebUtility.HtmlEncode(digest)).Append('"');
        sb.Append(" name=\"text\" rows=\"").Append(rows.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
        sb.Append(" spellcheck=\"false\" autocomplete=\"off\" role=\"textbox\" aria-multiline=\"true\">");
        sb.Append(WebUtility.HtmlEncode(text));
        sb.Append("</textarea>");
        return sb.ToString();
    }
}
