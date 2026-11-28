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

    /// <summary>
    /// 按基准解析**增量补丁**（<c>#!feature-patch v1 | base=&lt;digest&gt;</c>）：
    /// 只允许出现变更块/变更 facet —— 未出现的块/facet = 未变。
    /// <para>判红（整篇拒绝、零写）：<c>UnchangedEcho</c>（输出与基线相同）· <c>PatchEmptyBlock</c>（只有块头）· 既有只读/块头/未知块判据。</para>
    /// <para>与整篇模式共用 <c>Scan</c> 与差分（<see cref="FeatureDiffer"/>），不新增第二套解析。</para>
    /// </summary>
    public static FeatureParseResult ParsePatch(string? text, FeatureDocument baseline, IStructurePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);

        var faults = new List<FeatureFault>();
        var normalized = FeatureFormat.NormalizeNewlines(text);
        var lines = FeatureParserLines.Split(normalized);

        if (lines.Count == 0 || !lines[0].StartsWith(FeatureFormat.PatchDocumentHeader, StringComparison.Ordinal))
        {
            faults.Add(new FeatureFault(FeatureCodes.PatchHeaderMissing, "line1", string.Empty, null));
            return new FeatureParseResult(Array.Empty<FeatureParsedBlock>(), faults);
        }

        var parsedBlocks = FeatureParserLines.Scan(lines, baseline, faults, policy);
        FeatureParserLines.ValidateAgainstBaseline(baseline, parsedBlocks, faults, policy, patchMode: true);
        ValidatePatchDiscipline(baseline, parsedBlocks, faults);
        return new FeatureParseResult(parsedBlocks, faults);
    }

    /// <summary>
    /// 统一入口（按首行分派）：整篇头 ⇒ <see cref="Parse"/>；补丁头 ⇒ <see cref="ParsePatch"/>。
    /// <para>调用方无需判断形态；两种形态共用同一 parser 与同一差分/写回链。</para>
    /// </summary>
    public static FeatureParseResult ParseAuto(string? text, FeatureDocument baseline, IStructurePolicy? policy = null)
    {
        var firstLine = FirstLine(text);
        return firstLine.StartsWith(FeatureFormat.PatchDocumentHeader, StringComparison.Ordinal)
            ? ParsePatch(text, baseline, policy)
            : Parse(text, baseline, policy);
    }

    private static string FirstLine(string? text)
    {
        var normalized = FeatureFormat.NormalizeNewlines(text);
        var index = normalized.IndexOf(FeatureFormat.NewLine);
        return index < 0 ? normalized : normalized[..index];
    }

    /// <summary>补丁纪律：①无 facet 的块 ⇒ 红；②与基线等价的 facet ⇒ 红（未变更却输出）。</summary>
    private static void ValidatePatchDiscipline(
        FeatureDocument baseline,
        IReadOnlyList<FeatureParsedBlock> parsedBlocks,
        List<FeatureFault> faults)
    {
        foreach (var block in parsedBlocks)
        {
            // 合并块只搬运正文到目标，不做「变更/未变更」比较（目标块自身另有判据）。
            if (block.MergeInto is not null) continue;

            if (block.Facets.Count == 0)
            {
                faults.Add(new FeatureFault(FeatureCodes.PatchEmptyBlock, block.BlockId, block.BlockId, null));
                continue;
            }

            var source = FindBlock(baseline, block.BlockId);
            if (source is null) continue; // 未知块已由基准比对判红

            foreach (var facet in block.Facets)
            {
                var declared = FindFacet(source, facet.FacetId);
                if (declared?.Text is null) continue;

                var before = FeatureDiffer.NormalizeText(declared.Text.Text);
                var after = FeatureDiffer.NormalizeText(facet.Content);
                if (string.Equals(before, after, StringComparison.Ordinal))
                {
                    faults.Add(new FeatureFault(
                        FeatureCodes.UnchangedEcho, facet.FacetId, block.BlockId, facet.FacetId));
                }
            }
        }
    }

    private static FeatureSpec? FindBlock(FeatureDocument baseline, string blockId)
    {
        foreach (var block in baseline.Blocks)
        {
            if (string.Equals(block.BlockId, blockId, StringComparison.Ordinal)) return block;
        }

        return null;
    }

    private static FeatureFacet? FindFacet(FeatureSpec block, string facetId)
    {
        foreach (var facet in block.Facets)
        {
            if (string.Equals(facet.FacetId, facetId, StringComparison.Ordinal)) return facet;
        }

        return null;
    }
}
