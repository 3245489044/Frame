using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>解析出的 facet（内容 = facet 头到下一 facet 头 / 块头之间的原文行，行间 LF）。</summary>
public sealed record ParsedFacet(string FacetId, string Content);

/// <summary>解析出的块（含 facets）。</summary>
public sealed record ParsedBlock(string BlockId, string Kind, string Label, IReadOnlyList<ParsedFacet> Facets)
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

/// <summary>解析结果：块 + 受控 fault（空集 = 可提交）。</summary>
public sealed record EditSurfaceParseResult(IReadOnlyList<ParsedBlock> Blocks, IReadOnlyList<EditFault> Faults)
{
    /// <summary>是否可提交（无 fault）。</summary>
    public bool Ok => Faults.Count == 0;

    /// <summary>按 id 找块（缺失 ⇒ null）。</summary>
    public ParsedBlock? Find(string blockId)
    {
        foreach (var block in Blocks)
        {
            if (string.Equals(block.BlockId, blockId, StringComparison.Ordinal)) return block;
        }

        return null;
    }
}

/// <summary>
/// 编辑面解析器（<c>Parse</c> 唯一定义点）：文本 → 块/facet + fault。
/// <para>判据载体 = 结构与基准文档的逐块/逐 facet 比对（id/kind/label/序/只读内容），非执行者叙述。</para>
/// <para>未知块/facet <b>不静默剔除</b>：解析拒绝（保留但不写回会在下次合成时被覆盖丢失）。</para>
/// </summary>
public static class EditSurfaceParser
{
    /// <summary>按基准文档解析用户草稿。</summary>
    public static EditSurfaceParseResult Parse(string? text, EditSurfaceDocument baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);

        var faults = new List<EditFault>();
        var normalized = EditSurfaceFormat.NormalizeNewlines(text);
        var lines = EditSurfaceParserLines.Split(normalized);

        if (lines.Count == 0 || !lines[0].StartsWith(EditSurfaceFormat.DocumentHeader, StringComparison.Ordinal))
        {
            faults.Add(new EditFault(EditSurfaceCodes.DocumentHeaderMissing, "line1", string.Empty, null));
            return new EditSurfaceParseResult(Array.Empty<ParsedBlock>(), faults);
        }

        var parsedBlocks = EditSurfaceParserLines.Scan(lines, baseline, faults);
        EditSurfaceParserLines.ValidateAgainstBaseline(baseline, parsedBlocks, faults);
        return new EditSurfaceParseResult(parsedBlocks, faults);
    }
}
