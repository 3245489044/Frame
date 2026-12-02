using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>解析辅助（行扫描 / 基准比对）：与 <see cref="FeatureParser"/> 同一实现，拆文件仅为可读性。</summary>
internal static partial class FeatureParserLines
{
    /// <summary>扫描行，产出功能集合；只有「声明过的 facet id」才认作 facet 头，其余按正文处理。</summary>
    /// <param name="policy">结构策略（null ⇒ 未知块/缺块/合并指令一律 fail-closed）。</param>
    internal static IReadOnlyList<FeatureParsedBlock> Scan(
        IReadOnlyList<string> lines,
        FeatureDocument baseline,
        List<FeatureFault> faults,
        IStructurePolicy? policy)
    {
        var blocks = new List<FeatureParsedBlock>();
        var buffer = new List<string>();
        var facets = new List<FeatureParsedFacet>();

        string? blockId = null;
        var kind = string.Empty;
        var label = string.Empty;
        string? facetId = null;
        string? mergeInto = null;
        var isNew = false;
        var atBlockHead = false;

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
            blocks.Add(new FeatureParsedBlock(blockId, kind, label, facets.ToArray(), mergeInto));
            facets.Clear();
            blockId = null;
            mergeInto = null;
            isNew = false;
            atBlockHead = false;
        }

        for (var i = 1; i < lines.Count; i++)
        {
            var line = lines[i];

            if (line.StartsWith(FeatureFormat.BlockHeader + " ", StringComparison.Ordinal))
            {
                CommitBlock();
                ReadBlockHeader(line, out blockId, out kind, out label);
                // 非源块（块内无可写 Text facet）不在源码面：手写其块头 ⇒ 显式拒绝（禁静默吞）。
                if (blockId is not null && IsNonSourceBlock(baseline, blockId))
                {
                    faults.Add(new FeatureFault(FeatureCodes.BlockNotInSource, line, blockId, null, i + 1));
                    blockId = null;
                    kind = string.Empty;
                    label = string.Empty;
                    atBlockHead = false;
                    continue;
                }

                isNew = blockId is not null
                    && blockId.StartsWith(FeatureFormat.NewBlockPrefix, StringComparison.Ordinal);
                atBlockHead = blockId is not null;
                continue;
            }

            if (blockId is not null)
            {
                if (TryReadMergeDirective(line, out var target))
                {
                    // 合并指令只在「块头后、首个 facet 前」有效；其余位置报错并按正文保留（禁吞内容）。
                    if (!atBlockHead)
                    {
                        faults.Add(new FeatureFault(FeatureCodes.MergeDirectiveMisplaced, line, blockId, null, i + 1));
                    }
                    else
                    {
                        atBlockHead = false;
                        if (policy is null || !policy.Allows(kind, "merge"))
                        {
                            faults.Add(new FeatureFault(FeatureCodes.StructureOpUnsupported, line, blockId, null, i + 1));
                        }
                        else if (string.IsNullOrWhiteSpace(target))
                        {
                            faults.Add(new FeatureFault(FeatureCodes.MergeDirectiveInvalid, line, blockId, null, i + 1));
                        }
                        else
                        {
                            mergeInto = target;
                        }

                        continue;
                    }
                }

                var declared = isNew && policy is not null
                    ? TryReadDeclaredFacetHeader(line, policy.FacetIdsOf(kind))
                    : TryReadFacetHeader(line, baseline, blockId);
                if (declared is not null)
                {
                    CommitFacet();
                    facetId = declared;
                    atBlockHead = false;
                    continue;
                }

                if (line.StartsWith(FeatureFormat.FacetHeader + " ", StringComparison.Ordinal))
                {
                    var nonSource = TryReadNonSourceFacetHeader(line, baseline, blockId);
                    faults.Add(nonSource is null
                        ? new FeatureFault(FeatureCodes.FacetUnknown, line, blockId, null, i + 1)
                        : new FeatureFault(FeatureCodes.FacetNotInSource, line, blockId, nonSource, i + 1));
                }
            }

            if (facetId is not null) buffer.Add(line);
            if (blockId is not null) atBlockHead = false;
        }

        CommitBlock();
        return blocks;
    }

    /// <summary>
    /// 识别合并指令行：前缀命中且后继为空白/行尾 ⇒ 指令。
    /// <returns>true=指令行；<paramref name="target"/> null/空串 = 形态非法，非空 = 目标块 id。</returns>
    /// </summary>
    internal static bool TryReadMergeDirective(string line, out string? target)
    {
        target = null;
        var prefix = FeatureFormat.MergeDirectivePrefix;
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return false;
        if (line.Length > prefix.Length && !char.IsWhiteSpace(line[prefix.Length])) return false;

        var rest = line[prefix.Length..].Trim();
        if (!rest.StartsWith(FeatureFormat.MergeTargetKey, StringComparison.Ordinal))
        {
            target = string.Empty;
            return true;
        }

        var afterKey = rest[FeatureFormat.MergeTargetKey.Length..].TrimStart();
        if (afterKey.Length == 0 || afterKey[0] != '=')
        {
            target = string.Empty;
            return true;
        }

        target = afterKey[1..].Trim();
        return true;
    }

    /// <summary>新增块的 facet 头：候选必须属于声明给出的 facet 集（否则按正文/FacetUnknown）。</summary>
    private static string? TryReadDeclaredFacetHeader(string line, IReadOnlyList<string> declared)
    {
        const string prefix = FeatureFormat.FacetHeader + " ";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;

        var candidate = line[prefix.Length..].Trim();
        if (candidate.Length == 0) return null;

        foreach (var facetId in declared)
        {
            if (string.Equals(facetId, candidate, StringComparison.Ordinal)) return candidate;
        }

        return null;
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
                if (!FeatureProjection.IsSourceFacet(facet, baseline.SourcePolicy)) continue;
                if (string.Equals(facet.FacetId, candidate, StringComparison.Ordinal)) return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// 声明存在但不可进源码面的 facet（只读 Text / Selection / Derived）：
    /// 手写其句柄 ⇒ <see cref="FeatureCodes.FacetNotInSource"/>，与「从未声明」区分。
    /// </summary>
    private static string? TryReadNonSourceFacetHeader(string line, FeatureDocument baseline, string blockId)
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
                if (FeatureProjection.IsSourceFacet(facet, baseline.SourcePolicy)) continue;
                if (string.Equals(facet.FacetId, candidate, StringComparison.Ordinal)) return candidate;
            }
        }

        return null;
    }

    /// <summary>该块是否存在于基线但整块不进源码面（无可写 Text facet）。</summary>
    private static bool IsNonSourceBlock(FeatureDocument baseline, string blockId)
    {
        foreach (var block in baseline.Blocks)
        {
            if (!string.Equals(block.BlockId, blockId, StringComparison.Ordinal)) continue;
            return !FeatureProjection.IsSourceBlock(block, baseline.SourcePolicy);
        }

        return false;
    }

    /// <summary>块头解析（单源 = <see cref="FeatureFormat.TryParseBlockHeader"/>；本处只做可空适配）。</summary>
    private static void ReadBlockHeader(string line, out string? id, out string kind, out string label)
    {
        if (!FeatureFormat.TryParseBlockHeader(line, out var blockId, out kind, out label))
        {
            id = null;
            kind = string.Empty;
            label = string.Empty;
            return;
        }

        id = blockId;
    }
}
