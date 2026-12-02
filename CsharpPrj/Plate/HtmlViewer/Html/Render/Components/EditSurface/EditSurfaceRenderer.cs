#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>
/// 单一编辑面渲染器：按 block/facet 渲染（<b>不按域分支</b>），块序与 facet 序 = 视图模型序。
/// <para>纪律：不写状态、不取数；选择控件的候选由调用方注入（provider 快照）。</para>
/// <para>源码面只渲染 <see cref="Render"/>；视图面用 <see cref="RenderCells"/>（只读格，无编辑控件）。</para>
/// <para>编码点唯一 = <see cref="UiMarkup.FromText"/>（本类不得直接调用 <c>WebUtility.HtmlEncode</c>）。</para>
/// </summary>
public static class EditSurfaceRenderer
{
    /// <summary>渲染单一编辑面（视图模型 = 唯一输入）。</summary>
    public static string Render(EditSurfaceViewModel model, string cssClass = "edit-surface")
    {
        var refCommand = model.RefCommand;
        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(UiMarkup.FromText(cssClass).Html).Append("\" data-edit-surface=\"1\" data-digest=\"")
            .Append(UiMarkup.FromText(model.Digest).Html).Append("\">");

        if (model.WholeText is not null)
        {
            // 整篇模式：文本 facet 全部进正文（块头/句柄 = 语法）；选择/派生仍在框外（textarea 表达不了候选集）。
            AppendHint(sb, model);
            sb.Append(EditSurfaceTextarea.Render(model.WholeText, model.Digest));
            AppendNonTextFacets(sb, model.Blocks, refCommand);
        }
        else
        {
            foreach (var block in model.Blocks) AppendBlock(sb, block, refCommand);
        }

        sb.Append("</div>");
        return sb.ToString();
    }

    /// <summary>整篇模式提示区：语法提示 + 未生效角标（文案由宿主注入，本层只做编码与属性）。</summary>
    private static void AppendHint(StringBuilder sb, EditSurfaceViewModel model)
    {
        if (!string.IsNullOrWhiteSpace(model.Hint))
        {
            sb.Append("<p class=\"edit-surface-hint\" data-edit-surface-hint=\"1\">")
                .Append(UiMarkup.FromText(model.Hint).Html).Append("</p>");
        }

        if (!string.IsNullOrWhiteSpace(model.Notice))
        {
            sb.Append("<p class=\"edit-surface-notice\" data-edit-surface-unapplied=\"")
                .Append(model.UnappliedNewBlocks.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append("\">").Append(UiMarkup.FromText(model.Notice).Html).Append("</p>");
        }

        AppendPendingBlocks(sb, model);
    }

    /// <summary>待生效块列表（块级定位单点）：每项带块 id / 类型 / 首行摘要，供用户定位是哪一块。</summary>
    private static void AppendPendingBlocks(StringBuilder sb, EditSurfaceViewModel model)
    {
        if (model.PendingBlocks is not { Count: > 0 } pending) return;

        sb.Append("<ul class=\"edit-surface-pending\" data-edit-surface-pending=\"")
            .Append(pending.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\">");
        foreach (var block in pending)
        {
            sb.Append("<li class=\"edit-surface-pending-item\" data-pending-block=\"")
                .Append(UiMarkup.FromText(block.BlockId).Html).Append("\" data-pending-kind=\"")
                .Append(UiMarkup.FromText(block.Kind).Html).Append("\">")
                .Append("<span class=\"pending-block-id\">").Append(UiMarkup.FromText(block.BlockId).Html).Append("</span>")
                .Append("<span class=\"pending-block-label\">").Append(UiMarkup.FromText(block.Label).Html).Append("</span>")
                .Append("<span class=\"pending-block-line\">").Append(UiMarkup.FromText(block.FirstLine).Html).Append("</span>")
                .Append("</li>");
        }

        sb.Append("</ul>");
    }

    /// <summary>整篇模式下仍需渲染的非文本 facet（选择候选 + 只读派生），按块分组；无则零产出。</summary>
    private static void AppendNonTextFacets(
        StringBuilder sb, IReadOnlyList<EditSurfaceBlockView> blocks, string? refCommand)
    {
        foreach (var block in blocks)
        {
            var started = false;
            foreach (var facet in block.Facets)
            {
                if (facet.Kind == EditFacetViewKind.Text) continue;
                if (!started)
                {
                    sb.Append("<section class=\"edit-block\" data-block=\"").Append(UiMarkup.FromText(block.BlockKey).Html).Append("\">");
                    sb.Append("<header class=\"edit-block-header\">").Append(UiMarkup.FromText(block.Label).Html);
                    if (!string.IsNullOrWhiteSpace(block.Status))
                        sb.Append("<span class=\"edit-block-status\">").Append(UiMarkup.FromText(block.Status!).Html).Append("</span>");
                    if (!string.IsNullOrWhiteSpace(block.Verdict))
                        sb.Append("<span class=\"edit-block-verdict\">").Append(UiMarkup.FromText(block.Verdict!).Html).Append("</span>");
                    sb.Append("</header>");
                    started = true;
                }

                AppendNonTextFacet(sb, block.BlockKey, facet, refCommand);
                AppendRefs(sb, facet, refCommand);
            }

            if (started) sb.Append("</section>");
        }
    }

    private static void AppendBlock(StringBuilder sb, EditSurfaceBlockView block, string? refCommand)
    {
        sb.Append("<section class=\"edit-block\" data-block=\"").Append(UiMarkup.FromText(block.BlockKey).Html).Append("\">");
        sb.Append("<header class=\"edit-block-header\">").Append(UiMarkup.FromText(block.Label).Html);
        if (!string.IsNullOrWhiteSpace(block.Status))
            sb.Append("<span class=\"edit-block-status\">").Append(UiMarkup.FromText(block.Status!).Html).Append("</span>");
        if (!string.IsNullOrWhiteSpace(block.Verdict))
            sb.Append("<span class=\"edit-block-verdict\">").Append(UiMarkup.FromText(block.Verdict!).Html).Append("</span>");
        sb.Append("</header>");

        foreach (var facet in block.Facets)
        {
            if (facet.Kind == EditFacetViewKind.Text) sb.Append(TextFacetControl.Render(block.BlockKey, facet));
            else AppendNonTextFacet(sb, block.BlockKey, facet, refCommand);
            AppendRefs(sb, facet, refCommand);
        }

        sb.Append("</section>");
    }

    private static void AppendNonTextFacet(
        StringBuilder sb, string blockKey, EditFacetView facet, string? refCommand)
    {
        switch (facet.Kind)
        {
            case EditFacetViewKind.Selection:
                // 候选由 provider 快照注入（本渲染器不取数）；无快照 ⇒ 显式空因，不伪造默认选中。
                sb.Append(SelectionFacetControl.Render(
                    blockKey,
                    facet.FacetId,
                    facet.Options ?? Array.Empty<TextSelectionOptionView>(),
                    facet.SelectedKeys ?? Array.Empty<string>(),
                    facet.Single,
                    facet.EmptyReason));
                break;

            default:
                sb.Append("<div class=\"facet-derived\" data-facet=\"")
                    .Append(UiMarkup.FromText(facet.FacetId).Html).Append("\" data-readonly-reason=\"")
                    .Append(UiMarkup.FromText(facet.ReadonlyReason ?? "derived").Html)
                    .Append("\">").Append(UiMarkup.FromText(facet.Value).Html).Append("</div>");
                break;
        }
    }

    /// <summary>引用锚点渲染：kind/key/label 全经编码；命令 id 由宿主注入（未注入 ⇒ 只出数据属性，零点击行为）。</summary>
    private static void AppendRefs(StringBuilder sb, EditFacetView facet, string? refCommand)
    {
        if (facet.Refs is not { Count: > 0 } refs) return;

        sb.Append("<span class=\"facet-refs\" data-refs=\"").Append(refs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\">");
        foreach (var item in refs)
        {
            sb.Append("<a class=\"ref-chip\" data-ref-kind=\"").Append(UiMarkup.FromText(item.Kind).Html)
                .Append("\" data-ref-key=\"").Append(UiMarkup.FromText(item.Key).Html).Append('"');
            if (!string.IsNullOrWhiteSpace(refCommand))
            {
                var payload = "{\"kind\":\"" + item.Kind.Replace("\"", "\\\"", StringComparison.Ordinal)
                    + "\",\"key\":\"" + item.Key.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"}";
                sb.Append(" data-cmd=\"").Append(UiMarkup.FromText(refCommand).Html).Append('"')
                    .Append(" data-payload=\"").Append(UiMarkup.FromText(payload).Html).Append('"');
            }

            sb.Append('>')
                .Append(UiMarkup.FromText(string.IsNullOrWhiteSpace(item.Label) ? item.Key : item.Label).Html)
                .Append("</a>");
        }

        sb.Append("</span>");
    }

    /// <summary>视图面：只读格（一格一组），不含任何编辑控件。</summary>
    public static string RenderCells(IReadOnlyList<EditSurfaceBlockView> cells, string cssClass = "edit-surface-view")
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(UiMarkup.FromText(cssClass).Html).Append("\" data-view-cells=\"")
            .Append(cells.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\">");

        foreach (var cell in cells)
        {
            sb.Append("<section class=\"view-cell\" data-cell=\"").Append(UiMarkup.FromText(cell.BlockKey).Html).Append("\">");
            sb.Append("<header>").Append(UiMarkup.FromText(cell.Label).Html).Append("</header>");
            foreach (var facet in cell.Facets)
            {
                sb.Append("<div class=\"view-cell-line\" data-facet=\"").Append(UiMarkup.FromText(facet.FacetId).Html)
                    .Append("\">").Append(UiMarkup.FromText(facet.Value).Html).Append("</div>");
            }

            sb.Append("</section>");
        }

        sb.Append("</div>");
        return sb.ToString();
    }
}
