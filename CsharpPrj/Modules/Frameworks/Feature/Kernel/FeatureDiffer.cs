using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>
/// 功能差分（<c>Diff</c> 唯一定义点）：基准 ↔ 解析结果 → 写计划。
/// <para>只产变化项：未变 facet 不产 op（保证 <c>writeOps = diffOps</c>）；<c>Derived</c> 永不产 op。</para>
/// <para>输出顺序 = 功能序 → facet 序；事务按此顺序执行。</para>
/// </summary>
public static class FeatureDiffer
{
    /// <summary>
    /// 差分（只比较可写文本 facet 与选择 facet；只读被改由解析阶段产 fault，本处不重复报）。
    /// <para>结构操作（新增/删除/合并）仅当 <paramref name="policy"/> 非空且声明允许时产出；
    /// 顺序 = 文本 → 合并 → 新增 → 删除（删除最后，避免基线块缺失影响前面的目标查找）。</para>
    /// </summary>
    /// <param name="boundLocalIds">已绑定真实键的占位 id（部分成功后重放：不再产 AddOp，合并取其真实键）。</param>
    public static FeaturePlan Diff(
        FeatureDocument baseline,
        FeatureParseResult parsed,
        IReadOnlyDictionary<string, IReadOnlyList<string>> selections,
        IStructurePolicy? policy = null,
        IReadOnlyDictionary<string, string>? boundLocalIds = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(parsed);

        var ops = new List<FeatureOp>();
        var baselineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in baseline.Blocks) baselineIds.Add(block.BlockId);

        foreach (var block in baseline.Blocks)
        {
            var actual = parsed.Find(block.BlockId);
            foreach (var facet in block.Facets)
            {
                switch (facet.FacetKind)
                {
                    case FeatureFacetKind.Text when facet.Text is { Editable: true }:
                    {
                        // 可写文本必须出现在草稿里才比较（非源块整块不进源码 ⇒ 无 actual）。
                        if (actual is null) break;
                        var before = NormalizeText(facet.Text.Text);
                        var after = actual.ContentOf(facet.FacetId) ?? before;
                        if (!string.Equals(before, after, StringComparison.Ordinal))
                            ops.Add(new SetFeatureTextOp(block.BlockId, facet.FacetId, after, before, facet.Text.Target));
                        break;
                    }

                    case FeatureFacetKind.Text:
                        // 只读 Text 可进源码面（策略开启）但永不产 op：修改由解析期 FacetReadonlyEdited 拒绝。
                        break;

                    case FeatureFacetKind.Selection:
                    {
                        // 选择与源码面解耦：块整块不进源码（prompt）时仍须比较写回。
                        var before = baseline.SelectedKeysOf(block.BlockId, facet.FacetId);
                        var after = SelectedOf(selections, block.BlockId, facet.FacetId);
                        if (!SequenceEqual(before, after))
                        {
                            var spec = facet.Selection!;
                            ops.Add(new SetFeatureSelectionOp(
                                block.BlockId, facet.FacetId, after, null, spec.SourceId, spec.Scope, spec.Slot));
                        }

                        break;
                    }
                }
            }
        }

        if (policy is not null)
        {
            foreach (var block in parsed.Blocks)
            {
                if (block.MergeInto is null) continue;
                if (!policy.Allows(block.Kind, "merge")) continue;

                var source = Find(baseline, block.BlockId);
                // 键序：基线身份优先；否则取已绑定的真实键（同一逻辑块在部分成功后重放）；皆无 ⇒ 空（handler 拒绝）。
                var mergeKey = source?.Subject?.Identity;
                if (string.IsNullOrEmpty(mergeKey)
                    && boundLocalIds is not null
                    && boundLocalIds.TryGetValue(block.BlockId, out var boundKey))
                {
                    mergeKey = boundKey;
                }

                var facets = new List<FeatureMergeFacet>();
                var declared = policy.MergeFacetsOf(block.Kind);
                if (declared.Count > 0)
                {
                    foreach (var facetId in declared)
                    {
                        var text = block.ContentOf(facetId);
                        if (text is null) continue;
                        facets.Add(new FeatureMergeFacet(facetId, text));
                    }
                }
                else if (source is not null)
                {
                    foreach (var facet in source.Facets)
                    {
                        if (facet.FacetKind != FeatureFacetKind.Text || facet.Text is not { Editable: true }) continue;
                        var text = block.ContentOf(facet.FacetId);
                        if (text is null) continue;
                        facets.Add(new FeatureMergeFacet(facet.FacetId, text));
                    }
                }

                ops.Add(new MergeFeatureNodeOp(
                    block.BlockId, block.Kind, mergeKey ?? string.Empty,
                    block.MergeInto!, policy.MergeSeparatorOf(block.Kind),
                    facets, policy.EffectOf(block.Kind, "merge"), policy.WhenOf(block.Kind, "merge"),
                    source?.Status));
            }

            foreach (var block in parsed.Blocks)
            {
                if (baselineIds.Contains(block.BlockId)) continue;
                if (!policy.Allows(block.Kind, "add")) continue;
                // 已绑定真实键的占位块：本次是重放（禁二次新增 ⇒ 同逻辑轮只建一次）。
                if (boundLocalIds is not null && boundLocalIds.ContainsKey(block.BlockId)) continue;

                var facets = new List<FeatureAddFacet>();
                foreach (var facetId in policy.FacetIdsOf(block.Kind))
                {
                    var text = block.ContentOf(facetId);
                    if (text is null) continue;
                    facets.Add(new FeatureAddFacet(facetId, text));
                }

                ops.Add(new AddFeatureNodeOp(
                    block.BlockId, block.Kind, block.Label, facets,
                    policy.EffectOf(block.Kind, "add"), policy.WhenOf(block.Kind, "add")));
            }

            foreach (var block in baseline.Blocks)
            {
                // 删除判定只对可写源块：只读块可见但删除被解析期显式拒绝（BlockReadonlyRemoveRejected）。
                if (!FeatureProjection.IsWritableBlock(block)) continue;
                if (parsed.Find(block.BlockId) is not null) continue;
                if (!policy.Allows(block.Kind, "remove")) continue;

                ops.Add(new RemoveFeatureNodeOp(
                    block.BlockId, block.Kind, block.Subject?.Identity ?? string.Empty,
                    policy.EffectOf(block.Kind, "remove"), policy.WhenOf(block.Kind, "remove"), block.Status));
            }
        }

        return new FeaturePlan(ops, baseline.Digest);
    }

    private static FeatureSpec? Find(FeatureDocument baseline, string blockId)
    {
        foreach (var block in baseline.Blocks)
        {
            if (string.Equals(block.BlockId, blockId, StringComparison.Ordinal)) return block;
        }

        return null;
    }

    /// <summary>取选择集（未声明 ⇒ 空集）；已排序去重。</summary>
    public static IReadOnlyList<string> SelectedOf(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? selections,
        string blockId,
        string facetId)
    {
        if (selections is null || selections.Count == 0) return Array.Empty<string>();

        return selections.TryGetValue(FeatureKey.Of(blockId, facetId), out var keys)
            ? FeatureFormat.NormalizeKeys(keys)
            : Array.Empty<string>();
    }

    /// <summary>规范化正文（LF 归一 + 去尾部换行），供比较使用。</summary>
    public static string NormalizeText(string? text)
        => FeatureFormat.NormalizeNewlines(text).TrimEnd(FeatureFormat.NewLine);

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
