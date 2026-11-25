using System;
using System.Collections.Generic;
using System.Text;

namespace Feature;

internal static partial class FeatureParserLines
{
    /// <summary>按 LF 切行（末尾换行不产生空行）。</summary>
    internal static List<string> Split(string normalized)
    {
        var lines = new List<string>();
        if (normalized.Length == 0) return lines;

        var start = 0;
        for (var i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] != FeatureFormat.NewLine) continue;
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
            if (sb.Length > 0) sb.Append(FeatureFormat.NewLine);
            sb.Append(line);
        }

        return sb.ToString().TrimEnd(FeatureFormat.NewLine);
    }

    /// <summary>与基准文档比对（序 / 缺失 / 功能头 / facet 句柄 / 只读内容）。</summary>
    internal static void ValidateAgainstBaseline(
        FeatureDocument baseline,
        IReadOnlyList<FeatureParsedBlock> parsedBlocks,
        List<FeatureFault> faults)
    {
        var parsedById = new Dictionary<string, FeatureParsedBlock>(StringComparer.Ordinal);
        var baselineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in baseline.Blocks) baselineIds.Add(block.BlockId);

        foreach (var block in parsedBlocks)
        {
            if (!baselineIds.Contains(block.BlockId))
            {
                faults.Add(new FeatureFault(FeatureCodes.BlockUnknown, block.BlockId, block.BlockId, null));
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
            faults.Add(new FeatureFault(FeatureCodes.BlockReordered, string.Join(",", actualOrder), string.Empty, null));

        foreach (var block in baseline.Blocks)
        {
            if (!parsedById.TryGetValue(block.BlockId, out var actual))
            {
                faults.Add(new FeatureFault(FeatureCodes.BlockMissing, block.BlockId, block.BlockId, null));
                continue;
            }

            if (!string.Equals(actual.Kind, block.Kind, StringComparison.Ordinal)
                || !string.Equals(actual.Label, block.Label, StringComparison.Ordinal))
            {
                faults.Add(new FeatureFault(FeatureCodes.BlockHeaderMutated, block.BlockId, block.BlockId, null));
            }

            foreach (var facet in block.Facets)
            {
                if (facet.FacetKind != FeatureFacetKind.Text) continue;

                var content = actual.ContentOf(facet.FacetId);
                if (content is null)
                {
                    faults.Add(new FeatureFault(FeatureCodes.FacetHandleMissing, facet.FacetId, block.BlockId, facet.FacetId));
                    continue;
                }

                var expected = JoinBody(Split(FeatureFormat.NormalizeNewlines(facet.Text?.Text)));
                if (!facet.Text!.Editable && !string.Equals(content, expected, StringComparison.Ordinal))
                    faults.Add(new FeatureFault(FeatureCodes.FacetReadonlyEdited, facet.FacetId, block.BlockId, facet.FacetId));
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
