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

    /// <summary>与基准文档比对（序 / 缺失 / 功能头 / facet 句柄 / 只读内容 / 结构策略）。</summary>
    /// <param name="patchMode">补丁模式：未出现的块/facet = 未变（跳过缺失判据）；块序仍按基线子序列校验。</param>
    internal static void ValidateAgainstBaseline(
        FeatureDocument baseline,
        IReadOnlyList<FeatureParsedBlock> parsedBlocks,
        List<FeatureFault> faults,
        IStructurePolicy? policy,
        bool patchMode = false)
    {
        var parsedById = new Dictionary<string, FeatureParsedBlock>(StringComparer.Ordinal);
        var baselineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in baseline.Blocks) baselineIds.Add(block.BlockId);

        var parsedOrder = new List<string>();
        var newBlocks = new List<int>();
        var seenNew = new HashSet<string>(StringComparer.Ordinal);
        var lastBaselineIndex = -1;
        for (var i = 0; i < parsedBlocks.Count; i++)
        {
            var block = parsedBlocks[i];
            if (baselineIds.Contains(block.BlockId))
            {
                lastBaselineIndex = i;
                parsedOrder.Add(block.BlockId);
                if (!parsedById.ContainsKey(block.BlockId)) parsedById[block.BlockId] = block;
                continue;
            }

            var isNew = block.BlockId.StartsWith(FeatureFormat.NewBlockPrefix, StringComparison.Ordinal);
            if (isNew && policy is not null && policy.Allows(block.Kind, "add"))
            {
                // 占位 id 是本次提交内的临时身份：重复 ⇒ 两条 AddOp 同 BlockId（双建），必须判红。
                if (seenNew.Add(block.BlockId)) newBlocks.Add(i);
                else faults.Add(new FeatureFault(FeatureCodes.NewBlockDuplicate, block.BlockId, block.BlockId, null));
                continue;
            }

            faults.Add(new FeatureFault(FeatureCodes.BlockUnknown, block.BlockId, block.BlockId, null));
        }

        // 新增块只允许追加在既有块之后（块序 = 执行账本序，禁借新增实现重排）。
        foreach (var index in newBlocks)
        {
            if (index > lastBaselineIndex) continue;
            var id = parsedBlocks[index].BlockId;
            faults.Add(new FeatureFault(FeatureCodes.BlockReordered, id, id, null));
        }

        var expectedOrder = new List<string>();
        foreach (var block in baseline.Blocks)
        {
            if (parsedById.ContainsKey(block.BlockId)) expectedOrder.Add(block.BlockId);
        }

        if (!SequenceEqual(expectedOrder, parsedOrder))
            faults.Add(new FeatureFault(FeatureCodes.BlockReordered, string.Join(",", parsedOrder), string.Empty, null));

        foreach (var block in baseline.Blocks)
        {
            // 非源块不在源码面：缺席不是缺失，也不校验块头/句柄（写面只收源 facet）。
            if (!FeatureProjection.IsSourceBlock(block, baseline.SourcePolicy)) continue;

            if (!parsedById.TryGetValue(block.BlockId, out var actual))
            {
                // 只读块（源面可见但无可写 facet）被删：显式拒绝（可见但不可删），不得静默零 op。
                if (!FeatureProjection.IsWritableBlock(block))
                {
                    faults.Add(new FeatureFault(
                        FeatureCodes.BlockReadonlyRemoveRejected, block.BlockId, block.BlockId, null));
                    continue;
                }

                // 补丁模式：未出现的块 = 未变（「只输出更改的部分」），不构成缺失。
                if (patchMode) continue;
                // 缺块：仅当声明允许该块类型 remove 时豁免；否则保持原判据。
                if (policy is not null && policy.Allows(block.Kind, "remove")) continue;
                faults.Add(new FeatureFault(FeatureCodes.BlockMissing, block.BlockId, block.BlockId, null));
                continue;
            }

            if (!string.Equals(actual.Kind, block.Kind, StringComparison.Ordinal)
                || !string.Equals(actual.Label, block.Label, StringComparison.Ordinal))
            {
                faults.Add(new FeatureFault(FeatureCodes.BlockHeaderMutated, block.BlockId, block.BlockId, null));
            }

            // 合并块只搬运正文到目标，不要求带齐 facet 句柄（句柄校验对其无意义）。
            if (actual.MergeInto is not null) continue;

            foreach (var facet in block.Facets)
            {
                if (!FeatureProjection.IsSourceFacet(facet, baseline.SourcePolicy)) continue;

                var content = actual.ContentOf(facet.FacetId);
                if (content is null)
                {
                    // 补丁模式：未出现的 facet = 未变，不构成句柄缺失。
                    if (patchMode) continue;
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
