using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>
/// 编辑面投影器（<c>Project</c> 唯一定义点）：文档 → 只读视图格（一格一组：根块 + 子块）。
/// <para>视图面不产编辑控件、不取数、不写状态；写只在单一编辑面。</para>
/// <para>格数 = 根块数（<c>ParentBlockId</c> 缺失或指向不存在的块 ⇒ 视为根），同组内按文档序。</para>
/// </summary>
public static class EditSurfaceProjector
{
    /// <summary>投影只读视图格。</summary>
    public static IReadOnlyList<EditSurfaceCell> Project(EditSurfaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var byId = new Dictionary<string, EditBlockSpec>(StringComparer.Ordinal);
        foreach (var block in document.Blocks) byId[block.BlockId] = block;

        var cells = new List<EditSurfaceCell>();
        foreach (var root in document.Blocks)
        {
            if (!IsRoot(root, byId)) continue;

            var lines = new List<EditSurfaceCellLine>();
            AppendLines(root, document, lines);
            foreach (var child in document.Blocks)
            {
                if (!string.Equals(child.ParentBlockId, root.BlockId, StringComparison.Ordinal)) continue;
                AppendLines(child, document, lines);
            }

            cells.Add(new EditSurfaceCell(root.BlockId, root.Kind, root.Label, root.Status, root.Verdict, lines));
        }

        return cells;
    }

    private static bool IsRoot(EditBlockSpec block, IReadOnlyDictionary<string, EditBlockSpec> byId)
    {
        if (string.IsNullOrWhiteSpace(block.ParentBlockId)) return true;
        return !byId.ContainsKey(block.ParentBlockId!);
    }

    private static void AppendLines(EditBlockSpec block, EditSurfaceDocument document, List<EditSurfaceCellLine> lines)
    {
        foreach (var facet in block.Facets)
        {
            lines.Add(facet.FacetKind switch
            {
                EditFacetKind.Text => new EditSurfaceCellLine(
                    facet.FacetId,
                    facet.Label,
                    facet.FacetKind,
                    EditSurfaceFormat.NormalizeNewlines(facet.Text?.Text).TrimEnd(EditSurfaceFormat.NewLine),
                    facet.Text?.Editable ?? false,
                    facet.ReadonlyReason),

                EditFacetKind.Selection => new EditSurfaceCellLine(
                    facet.FacetId,
                    facet.Label,
                    facet.FacetKind,
                    string.Join(", ", document.SelectedKeysOf(block.BlockId, facet.FacetId)),
                    false,
                    facet.ReadonlyReason),

                _ => new EditSurfaceCellLine(
                    facet.FacetId,
                    facet.Label,
                    facet.FacetKind,
                    facet.ReadonlyReason ?? string.Empty,
                    false,
                    facet.ReadonlyReason),
            });
        }
    }
}
