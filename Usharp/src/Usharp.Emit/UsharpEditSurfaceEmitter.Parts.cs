using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Plate.DslMethod.Usharp;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

public static partial class UsharpEditSurfaceEmitter
{
    private static (JsonObject Doc, int Order, string Key)? ReadBlock(
        UsharpRecordDecl record,
        List<UsharpDiagnostic> diagnostics)
    {
        if (!TryRecord(record, BlockTable, diagnostics)) return null;

        var block = UsharpRecordJson.Str(record.Body, "block", string.Empty);
        if (string.IsNullOrWhiteSpace(block))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 block 值", record.SourceFile, record.LineNumber));
            return null;
        }

        if (!TryInt(record, "order", out var order, diagnostics)) return null;

        var doc = new JsonObject
        {
            ["block"] = block,
            ["kind"] = UsharpRecordJson.Str(record.Body, "kind", string.Empty),
            ["label"] = UsharpRecordJson.Str(record.Body, "label", string.Empty),
            ["subjectKind"] = UsharpRecordJson.Str(record.Body, "subjectKind", string.Empty),
            ["structure"] = UsharpRecordJson.Str(record.Body, "structure", string.Empty),
            ["statusRule"] = UsharpRecordJson.Str(record.Body, "statusRule", string.Empty),
            ["order"] = order,
        };
        return (doc, order, block);
    }

    private static (JsonObject Doc, int Order, string Key)? ReadFacet(
        UsharpRecordDecl record,
        List<UsharpDiagnostic> diagnostics)
    {
        if (!TryRecord(record, FacetTable, diagnostics)) return null;

        var block = UsharpRecordJson.Str(record.Body, "block", string.Empty);
        var facet = UsharpRecordJson.Str(record.Body, "facet", string.Empty);
        if (string.IsNullOrWhiteSpace(block) || string.IsNullOrWhiteSpace(facet))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 block / facet 值", record.SourceFile, record.LineNumber));
            return null;
        }

        if (!TryInt(record, "order", out var order, diagnostics)) return null;

        var doc = new JsonObject
        {
            ["block"] = block,
            ["facet"] = facet,
            ["kind"] = UsharpRecordJson.Str(record.Body, "kind", string.Empty),
            ["target"] = UsharpRecordJson.Str(record.Body, "target", string.Empty),
            ["sourceId"] = UsharpRecordJson.Str(record.Body, "sourceId", string.Empty),
            ["scope"] = UsharpRecordJson.Str(record.Body, "scope", string.Empty),
            ["slot"] = UsharpRecordJson.Str(record.Body, "slot", string.Empty),
            ["cardinality"] = UsharpRecordJson.Str(record.Body, "cardinality", string.Empty),
            ["reason"] = UsharpRecordJson.Str(record.Body, "reason", string.Empty),
            ["edge"] = UsharpRecordJson.Str(record.Body, "edge", string.Empty),
            ["direction"] = UsharpRecordJson.Str(record.Body, "direction", string.Empty),
            ["targetKinds"] = UsharpRecordJson.Str(record.Body, "targetKinds", string.Empty),
            ["order"] = order,
        };
        return (doc, order, block + "/" + facet);
    }

    private static (JsonObject Doc, int Order, string Key)? ReadOption(
        UsharpRecordDecl record,
        List<UsharpDiagnostic> diagnostics)
    {
        if (!TryRecord(record, OptionTable, diagnostics)) return null;

        var block = UsharpRecordJson.Str(record.Body, "block", string.Empty);
        var facet = UsharpRecordJson.Str(record.Body, "facet", string.Empty);
        var key = UsharpRecordJson.Str(record.Body, "key", string.Empty);
        if (string.IsNullOrWhiteSpace(block) || string.IsNullOrWhiteSpace(facet) || string.IsNullOrWhiteSpace(key))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 block / facet / key 值", record.SourceFile, record.LineNumber));
            return null;
        }

        if (!TryInt(record, "order", out var order, diagnostics)) return null;

        var doc = new JsonObject
        {
            ["block"] = block,
            ["facet"] = facet,
            ["key"] = key,
            ["label"] = UsharpRecordJson.Str(record.Body, "label", key),
            ["order"] = order,
        };
        return (doc, order, block + "/" + facet + "/" + key);
    }

    private static (JsonObject Doc, int Order, string Key)? ReadStructureRule(
        UsharpRecordDecl record,
        List<UsharpDiagnostic> diagnostics)
    {
        if (!TryRecord(record, StructureRuleTable, diagnostics)) return null;

        var block = UsharpRecordJson.Str(record.Body, "block", string.Empty);
        var op = UsharpRecordJson.Str(record.Body, "op", string.Empty);
        if (string.IsNullOrWhiteSpace(block) || string.IsNullOrWhiteSpace(op))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 block / op 值", record.SourceFile, record.LineNumber));
            return null;
        }

        if (!TryInt(record, "order", out var order, diagnostics)) return null;

        var doc = new JsonObject
        {
            ["block"] = block,
            ["op"] = op,
            ["when"] = UsharpRecordJson.Str(record.Body, "when", string.Empty),
            ["effect"] = UsharpRecordJson.Str(record.Body, "effect", string.Empty),
            ["order"] = order,
        };
        return (doc, order, block + "." + op);
    }

    private static (JsonObject Doc, int Order, string Key)? ReadMergeRule(
        UsharpRecordDecl record,
        List<UsharpDiagnostic> diagnostics)
    {
        if (!TryRecord(record, MergeRuleTable, diagnostics)) return null;

        var block = UsharpRecordJson.Str(record.Body, "block", string.Empty);
        if (string.IsNullOrWhiteSpace(block))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 block 值", record.SourceFile, record.LineNumber));
            return null;
        }

        if (!TryInt(record, "order", out var order, diagnostics)) return null;

        var doc = new JsonObject
        {
            ["block"] = block,
            ["facets"] = UsharpRecordJson.Str(record.Body, "facets", string.Empty),
            ["separator"] = UsharpRecordJson.Str(record.Body, "separator", string.Empty),
            ["order"] = order,
        };
        return (doc, order, block);
    }

    private static (JsonObject Doc, int Order, string Key)? ReadRelation(
        UsharpRecordDecl record,
        List<UsharpDiagnostic> diagnostics)
    {
        if (!TryRecord(record, RelationTable, diagnostics)) return null;

        var sourceId = UsharpRecordJson.Str(record.Body, "sourceId", string.Empty);
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 sourceId 值", record.SourceFile, record.LineNumber));
            return null;
        }

        if (!TryInt(record, "order", out var order, diagnostics)) return null;

        var doc = new JsonObject
        {
            ["sourceId"] = sourceId,
            ["edge"] = UsharpRecordJson.Str(record.Body, "edge", string.Empty),
            ["direction"] = UsharpRecordJson.Str(record.Body, "direction", string.Empty),
            ["cardinality"] = UsharpRecordJson.Str(record.Body, "cardinality", string.Empty),
            ["candidateScope"] = UsharpRecordJson.Str(record.Body, "candidateScope", string.Empty),
            ["applyEffect"] = UsharpRecordJson.Str(record.Body, "applyEffect", string.Empty),
            ["order"] = order,
        };
        return (doc, order, sourceId);
    }

    private static bool TryRecord(UsharpRecordDecl record, string table, List<UsharpDiagnostic> diagnostics)
    {
        if (!string.Equals(record.Table, table, StringComparison.Ordinal))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: table 必须为 {table}（实际 '{record.Table}'）",
                record.SourceFile, record.LineNumber));
            return false;
        }

        foreach (var line in record.UnparsedLines)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
        }

        return true;
    }

    private static bool TryInt(
        UsharpRecordDecl record,
        string field,
        out int value,
        List<UsharpDiagnostic> diagnostics)
    {
        var text = UsharpRecordJson.Str(record.Body, field, string.Empty);
        if (int.TryParse(text, out value)) return true;

        diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
            $"[Record] {record.RecordId}: {field} 必须为整数（实际 '{text}'）", record.SourceFile, record.LineNumber));
        value = 0;
        return false;
    }
}
