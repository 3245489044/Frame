#nullable enable

using System.Net;
using System.Text;

namespace UiBackend.Html;

/// <summary>
/// 文本 facet 控件：可写 ⇒ contenteditable 区域（写回经编辑面事务）；只读 ⇒ 只读区 + 原因可见。
/// <para>不判断业务可写性（由 facet 声明给 <c>Editable</c>）；不写状态、不取数。</para>
/// </summary>
public static class TextFacetControl
{
    /// <summary>渲染一个文本 facet。</summary>
    public static string Render(string blockId, EditFacetView facet, string cssClass = "facet-text")
    {
        var sb = new StringBuilder();

        if (facet.Editable)
        {
            sb.Append("<div class=\"").Append(WebUtility.HtmlEncode(cssClass)).Append("\"");
            sb.Append(" data-edit-facet=\"").Append(WebUtility.HtmlEncode(blockId + "/" + facet.FacetId)).Append('"');
            sb.Append(" data-block=\"").Append(WebUtility.HtmlEncode(blockId)).Append('"');
            sb.Append(" data-facet=\"").Append(WebUtility.HtmlEncode(facet.FacetId)).Append('"');
            sb.Append(" contenteditable=\"true\" role=\"textbox\" aria-label=\"")
                .Append(WebUtility.HtmlEncode(facet.Label)).Append("\">");
            sb.Append(WebUtility.HtmlEncode(facet.Value));
            sb.Append("</div>");
            return sb.ToString();
        }

        sb.Append("<div class=\"").Append(WebUtility.HtmlEncode(cssClass)).Append(" readonly\"");
        sb.Append(" data-block=\"").Append(WebUtility.HtmlEncode(blockId)).Append('"');
        sb.Append(" data-facet=\"").Append(WebUtility.HtmlEncode(facet.FacetId)).Append('"');
        sb.Append(" data-readonly-reason=\"").Append(WebUtility.HtmlEncode(facet.ReadonlyReason ?? string.Empty)).Append("\">");
        sb.Append("<pre class=\"facet-text-body\">").Append(WebUtility.HtmlEncode(facet.Value)).Append("</pre>");
        if (!string.IsNullOrWhiteSpace(facet.ReadonlyReason))
            sb.Append("<span class=\"facet-text-reason\">").Append(WebUtility.HtmlEncode(facet.ReadonlyReason!)).Append("</span>");
        sb.Append("</div>");
        return sb.ToString();
    }
}
