#nullable enable

using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>
/// 文本 facet 控件：可写 ⇒ contenteditable 区域（写回经编辑面事务）；只读 ⇒ 只读区 + 原因可见。
/// <para>不判断业务可写性（由 facet 声明给 <c>Editable</c>）；不写状态、不取数。</para>
/// <para>编码点唯一 = <see cref="UiMarkup.FromText"/>（本类不得直接调用 <c>WebUtility.HtmlEncode</c>）。</para>
/// </summary>
public static class TextFacetControl
{
    /// <summary>渲染一个文本 facet。</summary>
    public static string Render(string blockId, EditFacetView facet, string cssClass = "facet-text")
    {
        var sb = new StringBuilder();

        if (facet.Editable)
        {
            sb.Append("<div class=\"").Append(UiMarkup.FromText(cssClass).Html).Append("\"");
            sb.Append(" data-edit-facet=\"").Append(UiMarkup.FromText(blockId + "/" + facet.FacetId).Html).Append('"');
            sb.Append(" data-block=\"").Append(UiMarkup.FromText(blockId).Html).Append('"');
            sb.Append(" data-facet=\"").Append(UiMarkup.FromText(facet.FacetId).Html).Append('"');
            // 占位文案 = facet 声明标签；空值时由 CSS :empty::before 读取，不在载体里写死。
            sb.Append(" data-placeholder=\"").Append(UiMarkup.FromText(facet.Label).Html).Append('"');
            sb.Append(" contenteditable=\"true\" role=\"textbox\" aria-label=\"")
                .Append(UiMarkup.FromText(facet.Label).Html).Append("\">");
            sb.Append(UiMarkup.FromText(facet.Value).Html);
            sb.Append("</div>");
            return sb.ToString();
        }

        sb.Append("<div class=\"").Append(UiMarkup.FromText(cssClass).Html).Append(" readonly\"");
        sb.Append(" data-block=\"").Append(UiMarkup.FromText(blockId).Html).Append('"');
        sb.Append(" data-facet=\"").Append(UiMarkup.FromText(facet.FacetId).Html).Append('"');
        sb.Append(" data-readonly-reason=\"").Append(UiMarkup.FromText(facet.ReadonlyReason ?? string.Empty).Html).Append("\">");
        sb.Append("<pre class=\"facet-text-body\">").Append(UiMarkup.FromText(facet.Value).Html).Append("</pre>");
        if (!string.IsNullOrWhiteSpace(facet.ReadonlyReason))
            sb.Append("<span class=\"facet-text-reason\">").Append(UiMarkup.FromText(facet.ReadonlyReason!).Html).Append("</span>");
        sb.Append("</div>");
        return sb.ToString();
    }
}
