using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plate.DslMethod.Usharp;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>一次功能声明发射的产物：<c>feature-v1</c> JSON + 内容指纹 + 诊断。</summary>
public sealed record UsharpEditSurfaceResult(
    string? Json,
    string? Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 编辑面声明（<c>Config\ui\edit-surface.ushar</c>）→ 中立 JSON。
/// <para>真源 = <c>[Record] esblock_*</c> / <c>[Record] esfacet_*</c>；本发射器只做结构投影，语义合法性由门禁/运行期判。</para>
/// <para>指纹 = <c>{schema,blocks,facets}</c> 紧凑 JSON 的 SHA256；序列化使用宽松编码（中文原样）。</para>
/// </summary>
public static partial class UsharpEditSurfaceEmitter
{
    /// <summary>产物 schema 哨兵（唯一权威）。</summary>
    public const string Schema = "feature-v3";

    /// <summary>块记录前缀。</summary>
    public const string BlockRecordPrefix = "esblock_";

    /// <summary>facet 记录前缀。</summary>
    public const string FacetRecordPrefix = "esfacet_";

    /// <summary>候选记录前缀。</summary>
    public const string OptionRecordPrefix = "esoption_";

    /// <summary>结构规则记录前缀。</summary>
    public const string StructureRuleRecordPrefix = "esop_";

    /// <summary>合并规则记录前缀。</summary>
    public const string MergeRuleRecordPrefix = "esmerge_";

    /// <summary>关系记录前缀。</summary>
    public const string RelationRecordPrefix = "esrel_";

    /// <summary>关系表名。</summary>
    public const string RelationTable = "EditSurfaceRelation";

    /// <summary>块表名。</summary>
    public const string BlockTable = "EditSurfaceBlock";

    /// <summary>facet 表名。</summary>
    public const string FacetTable = "EditSurfaceFacet";

    /// <summary>候选表名。</summary>
    public const string OptionTable = "EditSurfaceOption";

    /// <summary>结构规则表名。</summary>
    public const string StructureRuleTable = "EditSurfaceStructureRule";

    /// <summary>合并规则表名。</summary>
    public const string MergeRuleTable = "EditSurfaceMergeRule";

    internal static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    internal static readonly JsonSerializerOptions IndentedOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    /// <summary>发射编辑面声明（缺表/无记录/无法解析的字段行 ⇒ 不产出）。</summary>
    public static UsharpEditSurfaceResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";

        foreach (var table in new[] { BlockTable, FacetTable })
        {
            if (compilation.Tables.Any(t => string.Equals(t.TableId, table, StringComparison.Ordinal))) continue;
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"编辑面声明不可产出：未找到 [Table] {table}", file, 1));
        }

        if (diagnostics.Count > 0) return new UsharpEditSurfaceResult(null, null, diagnostics);

        var blocks = new List<(JsonObject Doc, int Order, string Key)>();
        var facets = new List<(JsonObject Doc, int Order, string Key)>();
        var options = new List<(JsonObject Doc, int Order, string Key)>();
        var structureRules = new List<(JsonObject Doc, int Order, string Key)>();
        var mergeRules = new List<(JsonObject Doc, int Order, string Key)>();
        var relations = new List<(JsonObject Doc, int Order, string Key)>();

        foreach (var record in compilation.Records)
        {
            if (record.RecordId.StartsWith(BlockRecordPrefix, StringComparison.Ordinal))
            {
                var entry = ReadBlock(record, diagnostics);
                if (entry is not null) blocks.Add(entry.Value);
                continue;
            }

            if (record.RecordId.StartsWith(OptionRecordPrefix, StringComparison.Ordinal))
            {
                var entry = ReadOption(record, diagnostics);
                if (entry is not null) options.Add(entry.Value);
                continue;
            }

            if (record.RecordId.StartsWith(StructureRuleRecordPrefix, StringComparison.Ordinal))
            {
                var entry = ReadStructureRule(record, diagnostics);
                if (entry is not null) structureRules.Add(entry.Value);
                continue;
            }

            if (record.RecordId.StartsWith(MergeRuleRecordPrefix, StringComparison.Ordinal))
            {
                var entry = ReadMergeRule(record, diagnostics);
                if (entry is not null) mergeRules.Add(entry.Value);
                continue;
            }

            if (record.RecordId.StartsWith(RelationRecordPrefix, StringComparison.Ordinal))
            {
                var entry = ReadRelation(record, diagnostics);
                if (entry is not null) relations.Add(entry.Value);
                continue;
            }

            if (!record.RecordId.StartsWith(FacetRecordPrefix, StringComparison.Ordinal)) continue;
            var facet = ReadFacet(record, diagnostics);
            if (facet is not null) facets.Add(facet.Value);
        }

        if (blocks.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"编辑面声明不可产出：未找到任何 [Record] {BlockRecordPrefix}*", file, 1));
            return new UsharpEditSurfaceResult(null, null, diagnostics);
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
            return new UsharpEditSurfaceResult(null, null, diagnostics);

        var blocksArray = new JsonArray();
        foreach (var item in blocks.OrderBy(b => b.Order).ThenBy(b => b.Key, StringComparer.Ordinal))
            blocksArray.Add(item.Doc);

        var facetsArray = new JsonArray();
        foreach (var item in facets.OrderBy(f => f.Order).ThenBy(f => f.Key, StringComparer.Ordinal))
            facetsArray.Add(item.Doc);

        var optionsArray = new JsonArray();
        foreach (var item in options.OrderBy(o => o.Order).ThenBy(o => o.Key, StringComparer.Ordinal))
            optionsArray.Add(item.Doc);

        var structureRulesArray = new JsonArray();
        foreach (var item in structureRules.OrderBy(o => o.Order).ThenBy(o => o.Key, StringComparer.Ordinal))
            structureRulesArray.Add(item.Doc);

        var mergeRulesArray = new JsonArray();
        foreach (var item in mergeRules.OrderBy(o => o.Order).ThenBy(o => o.Key, StringComparer.Ordinal))
            mergeRulesArray.Add(item.Doc);

        var relationsArray = new JsonArray();
        foreach (var item in relations.OrderBy(o => o.Order).ThenBy(o => o.Key, StringComparer.Ordinal))
            relationsArray.Add(item.Doc);

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["blocks"] = blocksArray,
            ["facets"] = facetsArray,
            ["options"] = optionsArray,
            ["structureRules"] = structureRulesArray,
            ["mergeRules"] = mergeRulesArray,
            ["relations"] = relationsArray,
        };

        var compactJson = body.ToJsonString(CompactOptions);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(compactJson))).ToLowerInvariant();

        var document = JsonNode.Parse(compactJson)!.AsObject();
        document.Insert(1, "fingerprint", hash);

        return new UsharpEditSurfaceResult(document.ToJsonString(IndentedOptions), hash, diagnostics);
    }
}
