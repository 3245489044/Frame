using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>
/// 功能投影器（<c>Project</c> 唯一定义点）：文档 → 只读视图格（一格一组：根功能 + 子功能）。
/// <para>视图面不产编辑控件、不取数、不写状态；写只在单一功能面。</para>
/// <para>格数 = 根功能数（<c>ParentBlockId</c> 缺失或指向不存在的功能 ⇒ 视为根），同组内按文档序。</para>
/// </summary>
public static class FeatureProjector
{
    /// <summary>投影只读视图格。</summary>
    public static IReadOnlyList<FeatureCell> Project(FeatureDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var byId = new Dictionary<string, FeatureSpec>(StringComparer.Ordinal);
        foreach (var block in document.Blocks) byId[block.BlockId] = block;

        var cells = new List<FeatureCell>();
        foreach (var root in document.Blocks)
        {
            if (!IsRoot(root, byId)) continue;

            var lines = new List<FeatureCellLine>();
            AppendLines(root, document, lines);
            foreach (var child in document.Blocks)
            {
                if (!string.Equals(child.ParentBlockId, root.BlockId, StringComparison.Ordinal)) continue;
                AppendLines(child, document, lines);
            }

            cells.Add(new FeatureCell(root.BlockId, root.Kind, root.Label, root.Status, root.Verdict, lines));
        }

        return cells;
    }

    private static bool IsRoot(FeatureSpec block, IReadOnlyDictionary<string, FeatureSpec> byId)
    {
        if (string.IsNullOrWhiteSpace(block.ParentBlockId)) return true;
        return !byId.ContainsKey(block.ParentBlockId!);
    }

    private static void AppendLines(FeatureSpec block, FeatureDocument document, List<FeatureCellLine> lines)
    {
        foreach (var facet in block.Facets)
        {
            lines.Add(facet.FacetKind switch
            {
                FeatureFacetKind.Text => new FeatureCellLine(
                    facet.FacetId,
                    facet.Label,
                    facet.FacetKind,
                    FeatureFormat.NormalizeNewlines(facet.Text?.Text).TrimEnd(FeatureFormat.NewLine),
                    facet.Text?.Editable ?? false,
                    facet.ReadonlyReason),

                FeatureFacetKind.Selection => new FeatureCellLine(
                    facet.FacetId,
                    facet.Label,
                    facet.FacetKind,
                    string.Join(", ", document.SelectedKeysOf(block.BlockId, facet.FacetId)),
                    false,
                    facet.ReadonlyReason),

                _ => new FeatureCellLine(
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
