#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>
/// 选择 facet 控件：单选 = radio 组，多选 = checkbox 组。
/// <para>选项为空 / 不可读 ⇒ 渲染显式空因（<c>data-empty-reason</c>），<b>不伪造默认选中</b>。</para>
/// <para>选择结果只进编辑面侧车（<c>Selections</c>），不改文本。</para>
/// <para>编码点唯一 = <see cref="UiMarkup.FromText"/>（本类不得直接调用 <c>WebUtility.HtmlEncode</c>）。</para>
/// </summary>
public static class SelectionFacetControl
{
    /// <summary>渲染一个选择 facet。</summary>
    public static string Render(
        string blockId,
        string facetId,
        IReadOnlyList<TextSelectionOptionView> options,
        IReadOnlyList<string> selectedKeys,
        bool single,
        string? emptyReason,
        string cssClass = "facet-selection")
    {
        var handle = blockId + "/" + facetId;
        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(UiMarkup.FromText(cssClass).Html).Append("\"");
        sb.Append(" data-selection-facet=\"").Append(UiMarkup.FromText(handle).Html).Append('"');
        sb.Append(" data-block=\"").Append(UiMarkup.FromText(blockId).Html).Append('"');
        sb.Append(" data-facet=\"").Append(UiMarkup.FromText(facetId).Html).Append('"');
        sb.Append(" data-cardinality=\"").Append(single ? "single" : "multiple").Append("\">");

        if (options.Count == 0)
        {
            sb.Append("<span class=\"facet-selection-empty\" data-empty-reason=\"")
                .Append(UiMarkup.FromText(emptyReason ?? "selection-options-unavailable").Html)
                .Append("\">")
                .Append(UiMarkup.FromText(emptyReason ?? "选择项不可读").Html)
                .Append("</span></div>");
            return sb.ToString();
        }

        var inputType = single ? "radio" : "checkbox";
        var name = UiMarkup.FromText(handle).Html;
        foreach (var option in options)
        {
            sb.Append("<label class=\"facet-option\"><input type=\"").Append(inputType).Append("\" name=\"").Append(name)
                .Append("\" value=\"").Append(UiMarkup.FromText(option.Key).Html).Append('"');
            if (IsSelected(selectedKeys, option)) sb.Append(" checked");
            sb.Append(" /><span class=\"facet-option-label\">").Append(UiMarkup.FromText(option.Label).Html).Append("</span></label>");
        }

        sb.Append("</div>");
        return sb.ToString();
    }

    private static bool IsSelected(IReadOnlyList<string> selectedKeys, TextSelectionOptionView option)
    {
        if (option.Selected) return true;
        foreach (var key in selectedKeys)
        {
            if (string.Equals(key, option.Key, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
