using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Feature;

/// <summary>声明目录的查询面（与 <see cref="FeatureDeclarationCatalog.Parse"/> 同一实现，拆文件仅为可读性）。</summary>
public sealed partial class FeatureDeclarationCatalog
{
    /// <summary>按功能 id 查声明（缺失 ⇒ false）。</summary>
    public bool TryGetBlock(string blockId, out FeatureBlockDeclaration declaration)
    {
        if (string.IsNullOrWhiteSpace(blockId))
        {
            declaration = null!;
            return false;
        }

        return _byBlock.TryGetValue(blockId, out declaration!);
    }

    /// <summary>取某功能的 facet 声明（未知功能 ⇒ 空集）。</summary>
    public IReadOnlyList<FeatureFacetDeclaration> FacetsOf(string blockId)
    {
        var list = new List<FeatureFacetDeclaration>();
        foreach (var facet in _facets)
        {
            if (string.Equals(facet.Block, blockId, StringComparison.Ordinal)) list.Add(facet);
        }

        return list;
    }

    /// <summary>取某功能 + facet 的候选声明（无 ⇒ 空集）。</summary>
    public IReadOnlyList<FeatureOptionDeclaration> OptionsOf(string blockId, string facetId)
    {
        var list = new List<FeatureOptionDeclaration>();
        foreach (var option in _options)
        {
            if (string.Equals(option.Block, blockId, StringComparison.Ordinal)
                && string.Equals(option.Facet, facetId, StringComparison.Ordinal))
                list.Add(option);
        }

        return list;
    }

    /// <summary>按功能 + facet 查声明（缺失 ⇒ false）。</summary>
    public bool TryGetFacet(string blockId, string facetId, out FeatureFacetDeclaration declaration)
    {
        foreach (var facet in _facets)
        {
            if (string.Equals(facet.Block, blockId, StringComparison.Ordinal)
                && string.Equals(facet.Facet, facetId, StringComparison.Ordinal))
            {
                declaration = facet;
                return true;
            }
        }

        declaration = null!;
        return false;
    }

    private static string Str(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int Int(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : 0;
}
