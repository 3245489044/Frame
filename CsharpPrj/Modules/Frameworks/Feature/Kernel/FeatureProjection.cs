using System;

namespace Feature;

/// <summary>
/// 写面投影谓词（<c>IsSourceFacet/IsSourceBlock</c> 唯一定义点）：源码面只收可写内容。
/// <para>判据载体 = facet 结构（<c>Kind=Text ∧ Editable=true</c>），不解释域语义。</para>
/// <para>消费方：<see cref="FeatureComposer"/> · <see cref="FeatureParser"/> · <see cref="FeatureDiffer"/> · 编辑面提交侧。</para>
/// </summary>
public static class FeatureProjection
{
    /// <summary>该 facet 是否进源码面（可写 Text）。</summary>
    public static bool IsSourceFacet(FeatureFacet facet)
    {
        ArgumentNullException.ThrowIfNull(facet);
        return facet.FacetKind == FeatureFacetKind.Text && facet.Text is { Editable: true };
    }

    /// <summary>该块是否进源码面（至少一个可写 Text facet；否则整块不进源码，含块头）。</summary>
    public static bool IsSourceBlock(FeatureSpec block)
    {
        ArgumentNullException.ThrowIfNull(block);
        foreach (var facet in block.Facets)
        {
            if (IsSourceFacet(facet)) return true;
        }

        return false;
    }
}
