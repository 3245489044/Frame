using System;

namespace Feature;

/// <summary>
/// 写面投影谓词（<c>IsSourceFacet/IsSourceBlock/IsWritableBlock</c> 唯一定义点）。
/// <para>判据载体 = facet 结构（<c>Kind=Text</c> ∧ <c>Editable</c>），不解释域语义。</para>
/// <para>策略：<see cref="FeatureSourcePolicy.IncludeReadonly"/>=true 时只读 Text 也进源码面（供可见只读块）；</para>
/// <para>删除判定独立 = <see cref="IsWritableBlock"/>（只读块可见但不可删）。</para>
/// <para>消费方：<see cref="FeatureComposer"/> · <see cref="FeatureParser"/> · <see cref="FeatureDiffer"/> · 编辑面提交侧。</para>
/// </summary>
public static class FeatureProjection
{
    /// <summary>该 facet 是否进源码面（可写 Text；或策略允许时的只读 Text）。</summary>
    public static bool IsSourceFacet(FeatureFacet facet, FeatureSourcePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(facet);
        if (facet.FacetKind != FeatureFacetKind.Text || facet.Text is null) return false;
        if (facet.Text.Editable) return true;
        return (policy ?? FeatureSourcePolicy.Default).IncludeReadonly
            && !string.IsNullOrWhiteSpace(facet.ReadonlyReason);
    }

    /// <summary>该块是否进源码面（至少一个源 facet；否则整块不进源码，含块头）。</summary>
    public static bool IsSourceBlock(FeatureSpec block, FeatureSourcePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(block);
        foreach (var facet in block.Facets)
        {
            if (IsSourceFacet(facet, policy)) return true;
        }

        return false;
    }

    /// <summary>该块是否可删（存在可写 Text facet）：只读块源面可见但删除必须被显式拒绝。</summary>
    public static bool IsWritableBlock(FeatureSpec block)
    {
        ArgumentNullException.ThrowIfNull(block);
        foreach (var facet in block.Facets)
        {
            if (facet.FacetKind == FeatureFacetKind.Text && facet.Text is { Editable: true }) return true;
        }

        return false;
    }
}
