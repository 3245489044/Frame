using System;
using System.Collections.Generic;
using System.Text;

namespace Share.EditSurface;

internal static partial class EditSurfaceParserLines
{
    /// <summary>按 LF 切行（末尾换行不产生空行）。</summary>
    internal static List<string> Split(string normalized)
    {
        var lines = new List<string>();
        if (normalized.Length == 0) return lines;

        var start = 0;
        for (var i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] != EditSurfaceFormat.NewLine) continue;
            lines.Add(normalized[start..i]);
            start = i + 1;
        }

        if (start < normalized.Length) lines.Add(normalized[start..]);
        return lines;
    }

    /// <summary>正文行拼接（行间 LF、末尾去换行）。</summary>
    internal static string JoinBody(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            if (sb.Length > 0) sb.Append(EditSurfaceFormat.NewLine);
            sb.Append(line);
        }

        return sb.ToString().TrimEnd(EditSurfaceFormat.NewLine);
    }

    /// <summary>与基准文档比对（序 / 缺失 / 块头 / facet 句柄 / 只读内容）。</summary>
    internal static void ValidateAgainstBaseline(
        EditSurfaceDocument baseline,
        IReadOnlyList<ParsedBlock> parsedBlocks,
        List<EditFault> faults)
    {
        var parsedById = new Dictionary<string, ParsedBlock>(StringComparer.Ordinal);
        var baselineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in baseline.Blocks) baselineIds.Add(block.BlockId);

        foreach (var block in parsedBlocks)
        {
            if (!baselineIds.Contains(block.BlockId))
            {
                faults.Add(new EditFault(EditSurfaceCodes.BlockUnknown, block.BlockId, block.BlockId, null));
                continue;
            }

            if (!parsedById.ContainsKey(block.BlockId)) parsedById[block.BlockId] = block;
        }

        var expectedOrder = new List<string>();
        var actualOrder = new List<string>();
        foreach (var block in baseline.Blocks) expectedOrder.Add(block.BlockId);
        foreach (var block in parsedBlocks)
        {
            if (baselineIds.Contains(block.BlockId)) actualOrder.Add(block.BlockId);
        }

        if (!SequenceEqual(expectedOrder, actualOrder))
            faults.Add(new EditFault(EditSurfaceCodes.BlockReordered, string.Join(",", actualOrder), string.Empty, null));

        foreach (var block in baseline.Blocks)
        {
            if (!parsedById.TryGetValue(block.BlockId, out var actual))
            {
                faults.Add(new EditFault(EditSurfaceCodes.BlockMissing, block.BlockId, block.BlockId, null));
                continue;
            }

            if (!string.Equals(actual.Kind, block.Kind, StringComparison.Ordinal)
                || !string.Equals(actual.Label, block.Label, StringComparison.Ordinal))
            {
                faults.Add(new EditFault(EditSurfaceCodes.BlockHeaderMutated, block.BlockId, block.BlockId, null));
            }

            foreach (var facet in block.Facets)
            {
                if (facet.FacetKind != EditFacetKind.Text) continue;

                var content = actual.ContentOf(facet.FacetId);
                if (content is null)
                {
                    faults.Add(new EditFault(EditSurfaceCodes.FacetHandleMissing, facet.FacetId, block.BlockId, facet.FacetId));
                    continue;
                }

                var expected = JoinBody(Split(EditSurfaceFormat.NormalizeNewlines(facet.Text?.Text)));
                if (!facet.Text!.Editable && !string.Equals(content, expected, StringComparison.Ordinal))
                    faults.Add(new EditFault(EditSurfaceCodes.FacetReadonlyEdited, facet.FacetId, block.BlockId, facet.FacetId));
            }
        }
    }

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
