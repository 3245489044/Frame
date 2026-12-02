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

    /// <summary>该块类型的结构规则（声明序；无 ⇒ 空集）。</summary>
    public IReadOnlyList<FeatureStructureRuleDeclaration> StructureRulesOf(string blockId)
    {
        var list = new List<FeatureStructureRuleDeclaration>();
        foreach (var rule in _structureRules)
        {
            if (string.Equals(rule.Block, blockId, StringComparison.Ordinal)) list.Add(rule);
        }

        return list;
    }

    /// <summary>该块类型 + 操作的规则（无 ⇒ null）。</summary>
    public FeatureStructureRuleDeclaration? StructureRuleOf(string blockId, string op)
    {
        foreach (var rule in _structureRules)
        {
            if (string.Equals(rule.Block, blockId, StringComparison.Ordinal)
                && string.Equals(rule.Op, op, StringComparison.Ordinal)) return rule;
        }

        return null;
    }

    /// <summary>该块类型的合并规则（无 ⇒ null）。</summary>
    public FeatureMergeRuleDeclaration? MergeOf(string blockId)
    {
        foreach (var rule in _mergeRules)
        {
            if (string.Equals(rule.Block, blockId, StringComparison.Ordinal)) return rule;
        }

        return null;
    }

    /// <inheritdoc />
    public bool Allows(string kind, string op)
    {
        if (!_byBlock.TryGetValue(kind, out var block)) return false;
        foreach (var capability in SplitList(block.Structure))
        {
            if (string.Equals(capability, op, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    /// <inheritdoc />
    public string EffectOf(string kind, string op) => StructureRuleOf(kind, op)?.Effect ?? string.Empty;

    /// <inheritdoc />
    public string WhenOf(string kind, string op)
        => StructureRuleOf(kind, op) is { } rule && !string.IsNullOrWhiteSpace(rule.When)
            ? rule.When
            : StatusRuleOf(kind);

    /// <inheritdoc />
    public string StatusRuleOf(string kind) => _byBlock.TryGetValue(kind, out var block) ? block.StatusRule : string.Empty;

    /// <inheritdoc />
    public IReadOnlyList<string> FacetIdsOf(string kind)
    {
        var list = new List<string>();
        foreach (var facet in _facets)
        {
            if (!string.Equals(facet.Block, kind, StringComparison.Ordinal)) continue;
            // 只有可写 text facet 能由源码面新增（只读/Selection/Derived 不进源码）。
            if (!facet.IsWritableText) continue;
            list.Add(facet.Facet);
        }

        return list;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> MergeFacetsOf(string kind)
        => MergeOf(kind) is { } rule ? SplitList(rule.Facets) : Array.Empty<string>();

    /// <inheritdoc />
    public string MergeSeparatorOf(string kind) => MergeOf(kind)?.Separator ?? string.Empty;

    private static IReadOnlyList<string> SplitList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();

        var list = new List<string>();
        foreach (var part in value!.Split(','))
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0) list.Add(trimmed);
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

    /// <summary>按 sourceId 查关系声明（缺失 ⇒ false）。</summary>
    public bool TryGetRelation(string sourceId, out FeatureRelationDeclaration declaration)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            declaration = null!;
            return false;
        }

        return _bySourceId.TryGetValue(sourceId, out declaration!);
    }

    /// <summary>关系来源（未声明 ⇒ null）。</summary>
    public FeatureRelationDeclaration? RelationOf(string sourceId)
        => TryGetRelation(sourceId, out var declaration) ? declaration : null;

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
