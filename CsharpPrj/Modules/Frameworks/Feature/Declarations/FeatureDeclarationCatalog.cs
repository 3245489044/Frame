using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Feature;

/// <summary>
/// 声明产物目录（冻结 JSON 的唯一解析点）：哨兵校验 + 块/facet/候选查询。
/// <para>纪律：schema 不符 ⇒ 抛（禁拿旧产物当新声明）；未声明 facet 支持显式查询失败（调用方产 fault）。</para>
/// </summary>
public sealed partial class FeatureDeclarationCatalog : IStructurePolicy
{
    /// <summary>产物 schema 哨兵（唯一权威；与发射器一致）。</summary>
    public const string Schema = "feature-v3";

    private readonly List<FeatureBlockDeclaration> _blocks = new();
    private readonly List<FeatureFacetDeclaration> _facets = new();
    private readonly List<FeatureOptionDeclaration> _options = new();
    private readonly List<FeatureStructureRuleDeclaration> _structureRules = new();
    private readonly List<FeatureMergeRuleDeclaration> _mergeRules = new();
    private readonly List<FeatureRelationDeclaration> _relations = new();
    private readonly Dictionary<string, FeatureRelationDeclaration> _bySourceId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FeatureBlockDeclaration> _byBlock = new(StringComparer.Ordinal);

    /// <summary>生成产物声明的语义 fingerprint；旧产物缺失时为空，诊断可回退到原文 SHA-256。</summary>
    public string Fingerprint { get; private set; } = string.Empty;

    private FeatureDeclarationCatalog()
    {
    }

    /// <summary>全部功能声明（声明序）。</summary>
    public IReadOnlyList<FeatureBlockDeclaration> Blocks => _blocks;

    /// <summary>全部 facet（声明序）。</summary>
    public IReadOnlyList<FeatureFacetDeclaration> Facets => _facets;

    /// <summary>全部候选（声明序）。</summary>
    public IReadOnlyList<FeatureOptionDeclaration> Options => _options;

    /// <summary>全部结构规则（声明序）。</summary>
    public IReadOnlyList<FeatureStructureRuleDeclaration> StructureRules => _structureRules;

    /// <summary>全部合并规则（声明序）。</summary>
    public IReadOnlyList<FeatureMergeRuleDeclaration> MergeRules => _mergeRules;

    /// <summary>全部关系来源（声明序）。</summary>
    public IReadOnlyList<FeatureRelationDeclaration> Relations => _relations;

    /// <summary>可写文本 facet 数（目录判据的 writableFacetCount 来源）。</summary>
    public int WritableFacetCount
    {
        get
        {
            var count = 0;
            foreach (var facet in _facets)
            {
                if (facet.IsWritableText) count++;
            }

            return count;
        }
    }

    /// <summary>解析冻结产物（schema 缺失/不符、块重复 ⇒ 抛）。</summary>
    public static FeatureDeclarationCatalog Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(FeatureCodes.DeclarationSchemaMismatch + ":root-not-object");

        var schema = root.TryGetProperty("schema", out var schemaNode) ? schemaNode.GetString() : null;
        if (!string.Equals(schema, Schema, StringComparison.Ordinal))
            throw new InvalidOperationException(FeatureCodes.DeclarationSchemaMismatch + ":" + (schema ?? "(missing)"));

        var catalog = new FeatureDeclarationCatalog();
        if (root.TryGetProperty("fingerprint", out var fingerprintNode)
            && fingerprintNode.ValueKind == JsonValueKind.String)
        {
            catalog.Fingerprint = fingerprintNode.GetString() ?? string.Empty;
        }

        if (root.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in blocks.EnumerateArray())
            {
                var declaration = new FeatureBlockDeclaration(
                    Str(item, "block"),
                    Str(item, "kind"),
                    Str(item, "label"),
                    Str(item, "subjectKind"),
                    Int(item, "order"),
                    Str(item, "structure"),
                    Str(item, "statusRule"));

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
                var declaration = new FeatureFacetDeclaration(
                    Str(item, "block"),
                    Str(item, "facet"),
                    Str(item, "kind"),
                    Str(item, "target"),
                    Str(item, "sourceId"),
                    Str(item, "scope"),
                    Str(item, "slot"),
                    Str(item, "cardinality"),
                    Str(item, "reason"),
                    Int(item, "order"),
                    Str(item, "edge"),
                    Str(item, "direction"),
                    Str(item, "targetKinds"));

                if (string.IsNullOrWhiteSpace(declaration.Facet))
                    throw new InvalidOperationException(Schema + ":empty-facet-id");

                catalog._facets.Add(declaration);
            }
        }

        if (root.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in options.EnumerateArray())
            {
                var declaration = new FeatureOptionDeclaration(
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

        if (root.TryGetProperty("structureRules", out var structureRules) && structureRules.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in structureRules.EnumerateArray())
            {
                var declaration = new FeatureStructureRuleDeclaration(
                    Str(item, "block"),
                    Str(item, "op"),
                    Str(item, "when"),
                    Str(item, "effect"),
                    Int(item, "order"));

                if (string.IsNullOrWhiteSpace(declaration.Block) || string.IsNullOrWhiteSpace(declaration.Op))
                    throw new InvalidOperationException(Schema + ":structure-rule-shape");

                catalog._structureRules.Add(declaration);
            }
        }

        if (root.TryGetProperty("mergeRules", out var mergeRules) && mergeRules.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in mergeRules.EnumerateArray())
            {
                var declaration = new FeatureMergeRuleDeclaration(
                    Str(item, "block"),
                    Str(item, "facets"),
                    Str(item, "separator"),
                    Int(item, "order"));

                if (string.IsNullOrWhiteSpace(declaration.Block))
                    throw new InvalidOperationException(Schema + ":merge-rule-shape");

                catalog._mergeRules.Add(declaration);
            }
        }

        if (root.TryGetProperty("relations", out var relations) && relations.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in relations.EnumerateArray())
            {
                var declaration = new FeatureRelationDeclaration(
                    Str(item, "sourceId"),
                    Str(item, "edge"),
                    Str(item, "direction"),
                    Str(item, "cardinality"),
                    Str(item, "candidateScope"),
                    Str(item, "applyEffect"),
                    Int(item, "order"));

                if (string.IsNullOrWhiteSpace(declaration.SourceId))
                    throw new InvalidOperationException(Schema + ":relation-source-id");
                if (catalog._bySourceId.ContainsKey(declaration.SourceId))
                    throw new InvalidOperationException(Schema + ":duplicate-relation:" + declaration.SourceId);

                catalog._bySourceId[declaration.SourceId] = declaration;
                catalog._relations.Add(declaration);
            }
        }

        return catalog;
    }
}
