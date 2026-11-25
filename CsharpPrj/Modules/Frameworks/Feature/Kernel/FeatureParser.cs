using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>解析出的 facet（内容 = facet 头到下一 facet 头 / 功能头之间的原文行，行间 LF）。</summary>
public sealed record FeatureParsedFacet(string FacetId, string Content);

/// <summary>解析出的功能（含 facets）。</summary>
/// <param name="MergeInto">合并目标块 id（<c>#!merge into=</c>；null = 非合并块）。</param>
public sealed record FeatureParsedBlock(
    string BlockId, string Kind, string Label, IReadOnlyList<FeatureParsedFacet> Facets,
    string? MergeInto = null)
{
    /// <summary>取某 facet 内容（缺失 ⇒ null）。</summary>
    public string? ContentOf(string facetId)
    {
        foreach (var facet in Facets)
        {
            if (string.Equals(facet.FacetId, facetId, StringComparison.Ordinal)) return facet.Content;
        }

        return null;
    }
}

/// <summary>解析结果：功能集 + 受控 fault（空集 = 可提交）。</summary>
public sealed record FeatureParseResult(IReadOnlyList<FeatureParsedBlock> Blocks, IReadOnlyList<FeatureFault> Faults)
{
    /// <summary>是否可提交（无 fault）。</summary>
    public bool Ok => Faults.Count == 0;

    /// <summary>按 id 找功能（缺失 ⇒ null）。</summary>
    public FeatureParsedBlock? Find(string blockId)
    {
        foreach (var block in Blocks)
        {
            if (string.Equals(block.BlockId, blockId, StringComparison.Ordinal)) return block;
        }

        return null;
    }
}

/// <summary>
/// 功能解析器（<c>Parse</c> 唯一定义点）：文本 → 功能/facet + fault。
/// <para>判据载体 = 结构与基准文档的逐功能/逐 facet 比对（id/kind/label/序/只读内容），非执行者叙述。</para>
/// <para>未知功能/facet <b>不静默剔除</b>：解析拒绝（保留但不写回会在下次合成时被覆盖丢失）。</para>
/// </summary>
public static class FeatureParser
{
    /// <summary>按基准文档解析用户草稿（<paramref name="policy"/> 为空 ⇒ 结构变化 fail-closed，行为与引入结构前一致）。</summary>
    public static FeatureParseResult Parse(string? text, FeatureDocument baseline, IStructurePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);

        var faults = new List<FeatureFault>();
        var normalized = FeatureFormat.NormalizeNewlines(text);
        var lines = FeatureParserLines.Split(normalized);

        if (lines.Count == 0 || !lines[0].StartsWith(FeatureFormat.DocumentHeader, StringComparison.Ordinal))
        {
            faults.Add(new FeatureFault(FeatureCodes.DocumentHeaderMissing, "line1", string.Empty, null));
            return new FeatureParseResult(Array.Empty<FeatureParsedBlock>(), faults);
        }

        var parsedBlocks = FeatureParserLines.Scan(lines, baseline, faults, policy);
        FeatureParserLines.ValidateAgainstBaseline(baseline, parsedBlocks, faults, policy);
        return new FeatureParseResult(parsedBlocks, faults);
    }
}
