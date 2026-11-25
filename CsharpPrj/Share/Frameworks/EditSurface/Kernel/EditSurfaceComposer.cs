using System;
using System.Collections.Generic;
using System.Text;

namespace Share.EditSurface;

/// <summary>
/// 编辑面合成器（<c>Compose</c> 唯一定义点）：事实集 → canonical 文本 + facet 索引 + 选择侧车 + 内容指纹。
/// <para>纪律：① 稳定序 = <c>Order</c> 升序，同序按 <c>BlockId</c> 序数比较（两次合成逐字节相等）；</para>
/// <para>② 块头/facet 头只读（解析按 id 查回，用户改动 ⇒ 拒绝）；③ 文本逐行原样，不做转义/Markdown；</para>
/// <para>④ 末尾单换行；空正文的 facet 不产生正文行；⑤ 选择只进侧车，禁拼进文本。</para>
/// </summary>
public static class EditSurfaceComposer
{
    /// <summary>合成整篇编辑面（结构缺陷 ⇒ fail-fast，不产出半成品）。</summary>
    public static EditSurfaceDocument Compose(EditSurfaceFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var ordered = Order(facts.Blocks);
        Validate(ordered);

        var text = new StringBuilder(1024);
        text.Append(EditSurfaceFormat.DocumentHeader)
            .Append(' ').Append('|').Append(" view=").Append(facts.ViewKey ?? string.Empty)
            .Append(' ').Append('|').Append(" focus=").Append(facts.FocusKey ?? string.Empty)
            .Append(' ').Append('|').Append(" digest=").Append(facts.DigestSeed ?? string.Empty)
            .Append(EditSurfaceFormat.NewLine);

        var selections = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var block in ordered)
        {
            text.Append(EditSurfaceFormat.BlockHeader).Append(' ')
                .Append(block.BlockId).Append(' ')
                .Append(EditSurfaceFormat.HeaderSeparator).Append(' ')
                .Append(block.Kind).Append(' ')
                .Append(EditSurfaceFormat.HeaderSeparator).Append(' ')
                .Append(block.Label).Append(EditSurfaceFormat.NewLine);

            foreach (var facet in block.Facets)
            {
                switch (facet.FacetKind)
                {
                    case EditFacetKind.Text:
                        text.Append(EditSurfaceFormat.FacetHeader).Append(' ')
                            .Append(facet.FacetId).Append(EditSurfaceFormat.NewLine);
                        var body = EditSurfaceFormat.NormalizeNewlines(facet.Text?.Text);
                        if (body.Length > 0)
                        {
                            text.Append(body);
                            if (body[body.Length - 1] != EditSurfaceFormat.NewLine)
                                text.Append(EditSurfaceFormat.NewLine);
                        }

                        break;

                    case EditFacetKind.Selection:
                        selections[EditSurfaceKey.Of(block.BlockId, facet.FacetId)] =
                            EditSurfaceFormat.NormalizeKeys(facet.Selection?.SelectedKeys);
                        break;

                    case EditFacetKind.Derived:
                        break;
                }
            }
        }

        var composed = text.ToString();
        return new EditSurfaceDocument(
            composed,
            ordered,
            selections,
            EditSurfaceFormat.DigestOf(composed, selections),
            facts.Revision);
    }

    /// <summary>稳定序（Order 升序 → BlockId 序数）：排序单点，解析器/投影器共用同一序。</summary>
    public static IReadOnlyList<EditBlockSpec> Order(IReadOnlyList<EditBlockSpec>? blocks)
    {
        var list = new List<EditBlockSpec>(blocks?.Count ?? 0);
        if (blocks is null) return list;

        foreach (var block in blocks)
        {
            if (block is not null) list.Add(block);
        }

        list.Sort(static (a, b) =>
        {
            var byOrder = a.Order.CompareTo(b.Order);
            return byOrder != 0 ? byOrder : string.CompareOrdinal(a.BlockId, b.BlockId);
        });
        return list;
    }

    /// <summary>结构校验：块 id 空/重复、facet id 空/块内重复、facet 形态非法 ⇒ 结构缺陷（fail-fast）。</summary>
    public static void Validate(IReadOnlyList<EditBlockSpec> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);

        var blockIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in ordered)
        {
            if (string.IsNullOrWhiteSpace(block.BlockId))
                throw new InvalidOperationException(EditSurfaceCodes.BlockUnknown + ":empty-id");

            if (!blockIds.Add(block.BlockId))
                throw new InvalidOperationException(EditSurfaceCodes.BlockUnknown + ":duplicate:" + block.BlockId);

            var facetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var facet in block.Facets)
            {
                if (!facet.IsWellFormed(out var reason))
                    throw new InvalidOperationException(reason);

                if (!facetIds.Add(facet.FacetId))
                    throw new InvalidOperationException(EditSurfaceCodes.FacetAmbiguous + ":duplicate:" + block.BlockId + "/" + facet.FacetId);
            }
        }
    }
}
