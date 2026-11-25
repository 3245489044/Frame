using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>
/// 编辑面差分（<c>Diff</c> 唯一定义点）：基准 ↔ 解析结果 → 写计划。
/// <para>只产变化项：未变 facet 不产 op（保证 <c>writeOps = diffOps</c>）；<c>Derived</c> 永不产 op。</para>
/// <para>输出顺序 = block 序 → facet 序；事务按此顺序执行。</para>
/// </summary>
public static class EditSurfaceDiffer
{
    /// <summary>差分（只比较可写文本 facet 与选择 facet；只读被改由解析阶段产 fault，本处不重复报）。</summary>
    public static EditSurfacePlan Diff(
        EditSurfaceDocument baseline,
        EditSurfaceParseResult parsed,
        IReadOnlyDictionary<string, IReadOnlyList<string>> selections)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(parsed);

        var ops = new List<EditOp>();
        foreach (var block in baseline.Blocks)
        {
            var actual = parsed.Find(block.BlockId);
            if (actual is null) continue;

            foreach (var facet in block.Facets)
            {
                switch (facet.FacetKind)
                {
                    case EditFacetKind.Text when facet.Text is { Editable: true }:
                    {
                        var before = NormalizeText(facet.Text.Text);
                        var after = actual.ContentOf(facet.FacetId) ?? before;
                        if (!string.Equals(before, after, StringComparison.Ordinal))
                            ops.Add(new SetTextOp(block.BlockId, facet.FacetId, after, before, facet.Text.Target));
                        break;
                    }

                    case EditFacetKind.Selection:
                    {
                        var before = baseline.SelectedKeysOf(block.BlockId, facet.FacetId);
                        var after = SelectedOf(selections, block.BlockId, facet.FacetId);
                        if (!SequenceEqual(before, after))
                        {
                            var spec = facet.Selection!;
                            ops.Add(new SetSelectionOp(
                                block.BlockId, facet.FacetId, after, null, spec.SourceId, spec.Scope, spec.Slot));
                        }

                        break;
                    }
                }
            }
        }

        return new EditSurfacePlan(ops, baseline.Digest);
    }

    /// <summary>取选择集（未声明 ⇒ 空集）；已排序去重。</summary>
    public static IReadOnlyList<string> SelectedOf(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? selections,
        string blockId,
        string facetId)
    {
        if (selections is null || selections.Count == 0) return Array.Empty<string>();

        return selections.TryGetValue(EditSurfaceKey.Of(blockId, facetId), out var keys)
            ? EditSurfaceFormat.NormalizeKeys(keys)
            : Array.Empty<string>();
    }

    /// <summary>规范化正文（LF 归一 + 去尾部换行），供比较使用。</summary>
    public static string NormalizeText(string? text)
        => EditSurfaceFormat.NormalizeNewlines(text).TrimEnd(EditSurfaceFormat.NewLine);

    private static bool SequenceEqual(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal)) return false;
        }

        return true;
    }
}
