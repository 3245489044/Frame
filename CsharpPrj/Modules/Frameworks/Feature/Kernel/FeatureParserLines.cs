using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>解析辅助（行扫描 / 基准比对）：与 <see cref="FeatureParser"/> 同一实现，拆文件仅为可读性。</summary>
internal static partial class FeatureParserLines
{
    /// <summary>扫描行，产出功能集合；只有「声明过的 facet id」才认作 facet 头，其余按正文处理。</summary>
    internal static IReadOnlyList<FeatureParsedBlock> Scan(
        IReadOnlyList<string> lines,
        FeatureDocument baseline,
        List<FeatureFault> faults)
    {
        var blocks = new List<FeatureParsedBlock>();
        var buffer = new List<string>();
        var facets = new List<FeatureParsedFacet>();

        string? blockId = null;
        var kind = string.Empty;
        var label = string.Empty;
        string? facetId = null;

        void CommitFacet()
        {
            if (facetId is null) return;
            facets.Add(new FeatureParsedFacet(facetId, JoinBody(buffer)));
            buffer.Clear();
            facetId = null;
        }

        void CommitBlock()
        {
            CommitFacet();
            if (blockId is null) return;
            blocks.Add(new FeatureParsedBlock(blockId, kind, label, facets.ToArray()));
            facets.Clear();
            blockId = null;
        }

        for (var i = 1; i < lines.Count; i++)
        {
            var line = lines[i];

            if (line.StartsWith(FeatureFormat.BlockHeader + " ", StringComparison.Ordinal))
            {
                CommitBlock();
                ReadBlockHeader(line, out blockId, out kind, out label);
                continue;
            }

            if (blockId is not null)
            {
                var declared = TryReadFacetHeader(line, baseline, blockId);
                if (declared is not null)
                {
                    CommitFacet();
                    facetId = declared;
                    continue;
                }

                if (line.StartsWith(FeatureFormat.FacetHeader + " ", StringComparison.Ordinal))
                    faults.Add(new FeatureFault(FeatureCodes.FacetUnknown, line, blockId, null));
            }

            if (facetId is not null) buffer.Add(line);
        }

        CommitBlock();
        return blocks;
    }

    private static string? TryReadFacetHeader(string line, FeatureDocument baseline, string blockId)
    {
        const string prefix = FeatureFormat.FacetHeader + " ";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;

        var candidate = line[prefix.Length..].Trim();
        if (candidate.Length == 0) return null;

        foreach (var block in baseline.Blocks)
        {
            if (!string.Equals(block.BlockId, blockId, StringComparison.Ordinal)) continue;
            foreach (var facet in block.Facets)
            {
                if (facet.FacetKind != FeatureFacetKind.Text) continue;
                if (string.Equals(facet.FacetId, candidate, StringComparison.Ordinal)) return candidate;
            }
        }

        return null;
    }

    private static void ReadBlockHeader(string line, out string? id, out string kind, out string label)
    {
        var body = line[(FeatureFormat.BlockHeader.Length + 1)..];
        var parts = body.Split(FeatureFormat.HeaderSeparator);
        id = parts.Length > 0 && parts[0].Trim().Length > 0 ? parts[0].Trim() : null;
        kind = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        label = parts.Length > 2 ? parts[2].Trim() : string.Empty;
    }
}
