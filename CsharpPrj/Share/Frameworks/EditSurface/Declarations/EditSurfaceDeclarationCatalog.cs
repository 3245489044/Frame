using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Share.EditSurface;

/// <summary>
/// 声明产物目录（冻结 JSON 的唯一解析点）：哨兵校验 + 块/facet 查询。
/// <para>纪律：schema 不符 ⇒ 抛（禁拿旧产物当新声明）；未声明 facet 支持显式查询失败（调用方产 fault）。</para>
/// </summary>
public sealed class EditSurfaceDeclarationCatalog
{
    /// <summary>产物 schema 哨兵（唯一权威；与发射器一致）。</summary>
    public const string Schema = "edit-surface-v1";

    private readonly List<EditSurfaceBlockDeclaration> _blocks = new();
    private readonly List<EditSurfaceFacetDeclaration> _facets = new();
    private readonly List<EditSurfaceOptionDeclaration> _options = new();
    private readonly Dictionary<string, EditSurfaceBlockDeclaration> _byBlock = new(StringComparer.Ordinal);

    private EditSurfaceDeclarationCatalog()
    {
    }

    /// <summary>全部块（声明序）。</summary>
    public IReadOnlyList<EditSurfaceBlockDeclaration> Blocks => _blocks;

    /// <summary>全部 facet（声明序）。</summary>
    public IReadOnlyList<EditSurfaceFacetDeclaration> Facets => _facets;

    /// <summary>全部候选（声明序）。</summary>
    public IReadOnlyList<EditSurfaceOptionDeclaration> Options => _options;

    /// <summary>解析冻结产物（schema 缺失/不符、块重复 ⇒ 抛）。</summary>
    public static EditSurfaceDeclarationCatalog Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(Schema + ":root-not-object");

        var schema = root.TryGetProperty("schema", out var schemaNode) ? schemaNode.GetString() : null;
        if (!string.Equals(schema, Schema, StringComparison.Ordinal))
            throw new InvalidOperationException(Schema + ":schema-mismatch:" + (schema ?? "(missing)"));

        var catalog = new EditSurfaceDeclarationCatalog();

        if (root.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in blocks.EnumerateArray())
            {
                var declaration = new EditSurfaceBlockDeclaration(
                    Str(item, "block"),
                    Str(item, "kind"),
                    Str(item, "label"),
                    Str(item, "subjectKind"),
                    Int(item, "order"));

                if (string.IsNullOrWhiteSpace(declaration.Block))
                    throw new InvalidOperationException(Schema + ":empty-block-id");
                if (catalog._byBlock.ContainsKey(declaration.Block))
                    throw new InvalidOperationException(Schema + ":duplicate-block:" + declaration.Block);

                catalog._byBlock[declaration.Block] = declaration;
                catalog._blocks.Add(declaration);
            }
        }

        if (root.TryGetProperty("facets", out var facets) && facets.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in facets.EnumerateArray())
            {
                var declaration = new EditSurfaceFacetDeclaration(
                    Str(item, "block"),
                    Str(item, "facet"),
                    Str(item, "kind"),
                    Str(item, "target"),
                    Str(item, "sourceId"),
                    Str(item, "scope"),
                    Str(item, "slot"),
                    Str(item, "cardinality"),
                    Str(item, "reason"),
                    Int(item, "order"));

                if (string.IsNullOrWhiteSpace(declaration.Facet))
                    throw new InvalidOperationException(Schema + ":empty-facet-id");

                catalog._facets.Add(declaration);
            }
        }

        if (root.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in options.EnumerateArray())
            {
                var declaration = new EditSurfaceOptionDeclaration(
                    Str(item, "block"),
                    Str(item, "facet"),
                    Str(item, "key"),
                    Str(item, "label"),
                    Int(item, "order"));

                if (string.IsNullOrWhiteSpace(declaration.Block)
                    || string.IsNullOrWhiteSpace(declaration.Facet)
                    || string.IsNullOrWhiteSpace(declaration.Key))
                    throw new InvalidOperationException(Schema + ":option-shape");

                catalog._options.Add(declaration);
            }
        }

        return catalog;
    }

    /// <summary>按块 id 查声明（缺失 ⇒ false）。</summary>
    public bool TryGetBlock(string blockId, out EditSurfaceBlockDeclaration declaration)
    {
        if (string.IsNullOrWhiteSpace(blockId))
        {
            declaration = null!;
            return false;
        }

        return _byBlock.TryGetValue(blockId, out declaration!);
    }

    /// <summary>取某块的 facet 声明（未知块 ⇒ 空集）。</summary>
    public IReadOnlyList<EditSurfaceFacetDeclaration> FacetsOf(string blockId)
    {
        var list = new List<EditSurfaceFacetDeclaration>();
        foreach (var facet in _facets)
        {
            if (string.Equals(facet.Block, blockId, StringComparison.Ordinal)) list.Add(facet);
        }

        return list;
    }

    /// <summary>取某块 + facet 的候选声明（无 ⇒ 空集）。</summary>
    public IReadOnlyList<EditSurfaceOptionDeclaration> OptionsOf(string blockId, string facetId)
    {
        var list = new List<EditSurfaceOptionDeclaration>();
        foreach (var option in _options)
        {
            if (string.Equals(option.Block, blockId, StringComparison.Ordinal)
                && string.Equals(option.Facet, facetId, StringComparison.Ordinal))
                list.Add(option);
        }

        return list;
    }

    /// <summary>按块 + facet 查声明（缺失 ⇒ false）。</summary>
    public bool TryGetFacet(string blockId, string facetId, out EditSurfaceFacetDeclaration declaration)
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
