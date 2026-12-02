using System;
using System.Collections.Generic;
using System.Text;

namespace Feature;

/// <summary>
/// 功能合成器（<c>Compose</c> 唯一定义点）：事实集 → canonical 文本 + facet 索引 + 选择侧车 + 内容指纹。
/// <para>纪律：① 稳定序 = <c>Order</c> 升序，同序按 <c>BlockId</c> 序数比较（两次合成逐字节相等）；</para>
/// <para>② 功能头/facet 头只读（解析按 id 查回，用户改动 ⇒ 拒绝）；③ 文本逐行原样，不做转义/Markdown；</para>
/// <para>④ 末尾单换行；空正文的 facet 不产生正文行；⑤ 选择只进侧车，禁拼进文本。</para>
/// </summary>
public static class FeatureComposer
{
    /// <summary>合成整篇功能面（结构缺陷 ⇒ fail-fast，不产出半成品）。</summary>
    public static FeatureDocument Compose(FeatureFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var ordered = Order(facts.Blocks);
        Validate(ordered);
        var policy = facts.SourcePolicy ?? FeatureSourcePolicy.Default;

        var text = new StringBuilder(1024);
        text.Append(FeatureFormat.DocumentHeader)
            .Append(' ').Append('|').Append(" view=").Append(facts.ViewKey ?? string.Empty)
            .Append(' ').Append('|').Append(" focus=").Append(facts.FocusKey ?? string.Empty)
            .Append(' ').Append('|').Append(" digest=").Append(facts.DigestSeed ?? string.Empty)
            .Append(FeatureFormat.NewLine);

        var selections = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var block in ordered)
        {
            // 选择侧车与源码面解耦：块整块不进源码时，选择仍须可写/可读（prompt.mode）。
            foreach (var facet in block.Facets)
            {
                if (facet.FacetKind != FeatureFacetKind.Selection) continue;
                selections[FeatureKey.Of(block.BlockId, facet.FacetId)] =
                    FeatureFormat.NormalizeKeys(facet.Selection?.SelectedKeys);
            }

            // 写面只收源 facet（默认可写；策略允许时含只读 Text）：无源 facet 的块整块不进源码（含块头），仍留在 Blocks 供读面。
            if (!FeatureProjection.IsSourceBlock(block, policy)) continue;

            text.Append(FeatureFormat.BlockHeader).Append(' ')
                .Append(block.BlockId).Append(' ')
                .Append(FeatureFormat.HeaderSeparator).Append(' ')
                .Append(block.Kind).Append(' ')
                .Append(FeatureFormat.HeaderSeparator).Append(' ')
                .Append(block.Label).Append(FeatureFormat.NewLine);

            foreach (var facet in block.Facets)
            {
                if (!FeatureProjection.IsSourceFacet(facet, policy)) continue;

                text.Append(FeatureFormat.FacetHeader).Append(' ')
                    .Append(facet.FacetId).Append(FeatureFormat.NewLine);
                var body = FeatureFormat.NormalizeNewlines(facet.Text!.Text);
                if (body.Length > 0)
                {
                    text.Append(body);
                    if (body[body.Length - 1] != FeatureFormat.NewLine)
                        text.Append(FeatureFormat.NewLine);
                }
            }
        }

        var composed = text.ToString();
        return new FeatureDocument(
            composed,
            ordered,
            selections,
            FeatureFormat.DigestOf(composed, selections),
            facts.Revision)
        {
            SourcePolicy = policy,
        };
    }

    /// <summary>稳定序（Order 升序 → BlockId 序数）：排序单点，解析器/投影器共用同一序。</summary>
    public static IReadOnlyList<FeatureSpec> Order(IReadOnlyList<FeatureSpec>? blocks)
    {
        var list = new List<FeatureSpec>(blocks?.Count ?? 0);
        if (blocks is null) return list;

        foreach (var block in blocks)
        {
            if (block is not null) list.Add(block);
        }

        list.Sort(static (a, b) =>
        {
            var byOrder = a.Order.CompareTo(b.Order);
            return byOrder != 0 ? byOrder : string.CompareOrdinal(a.BlockId, b.BlockId);
        });
        return list;
    }

    /// <summary>结构校验：功能 id 空/重复、facet id 空/功能内重复、facet 形态非法 ⇒ 结构缺陷（fail-fast）。</summary>
    public static void Validate(IReadOnlyList<FeatureSpec> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);

        var blockIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in ordered)
        {
            if (string.IsNullOrWhiteSpace(block.BlockId))
                throw new InvalidOperationException(FeatureCodes.BlockUnknown + ":empty-id");

            if (!blockIds.Add(block.BlockId))
                throw new InvalidOperationException(FeatureCodes.BlockUnknown + ":duplicate:" + block.BlockId);

            var facetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var facet in block.Facets)
            {
                if (!facet.IsWellFormed(out var reason))
                    throw new InvalidOperationException(reason);

                if (!facetIds.Add(facet.FacetId))
                    throw new InvalidOperationException(FeatureCodes.FacetAmbiguous + ":duplicate:" + block.BlockId + "/" + facet.FacetId);
            }
        }
    }
}
