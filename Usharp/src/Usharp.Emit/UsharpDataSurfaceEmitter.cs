using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Plate.DslMethod.Usharp;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>一次数据面声明发射的产物：<c>data-surfaces-v1</c> JSON + 内容指纹 + 诊断。</summary>
public sealed record UsharpDataSurfaceResult(
    string? Json,
    string? Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 工作台数据面声明（<c>Config\ui\data-surfaces.ushar</c>）→ 中立 JSON。
/// <para>真源 = <c>[Table] DataSurface</c> / <c>DataSurfaceField</c> / <c>DataSurfaceFilter</c>；只做结构投影，语义闭合由目录/门禁判。</para>
/// </summary>
public static class UsharpDataSurfaceEmitter
{
    public const string Schema = "data-surfaces-v1";
    public const string SurfaceTable = "DataSurface";
    public const string FieldTable = "DataSurfaceField";
    public const string FilterTable = "DataSurfaceFilter";

    public static UsharpDataSurfaceResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";
        if (!compilation.Tables.Any(t => string.Equals(t.TableId, SurfaceTable, StringComparison.Ordinal)))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"数据面声明不可产出：未找到 [Table] {SurfaceTable}", file, 1));
            return new UsharpDataSurfaceResult(null, null, diagnostics);
        }

        var surfaces = new Dictionary<string, SurfaceBuilder>(StringComparer.Ordinal);
        var order = new List<(string Id, int Order)>();
        foreach (var record in compilation.Records)
        {
            if (string.Equals(record.Table, SurfaceTable, StringComparison.Ordinal))
            {
                if (!UsharpRecordJson.ReportUnparsedLines(record, diagnostics, UsharpCodes.UiDeclarationShapeInvalid))
                    continue;
                var surfaceId = UsharpRecordJson.Str(record.Body, "surfaceId", string.Empty);
                if (string.IsNullOrWhiteSpace(surfaceId))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: 缺 surfaceId 值", record.SourceFile, record.LineNumber));
                    continue;
                }
                if (!TryInt(record, "order", out var surfaceOrder, diagnostics)) continue;
                if (surfaces.ContainsKey(surfaceId))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: surfaceId='{surfaceId}' 重复声明", record.SourceFile, record.LineNumber));
                    continue;
                }
                surfaces[surfaceId] = new SurfaceBuilder(record.Body, surfaceId, surfaceOrder);
                order.Add((surfaceId, surfaceOrder));
            }
        }

        foreach (var record in compilation.Records)
        {
            if (string.Equals(record.Table, FieldTable, StringComparison.Ordinal))
            {
                if (!UsharpRecordJson.ReportUnparsedLines(record, diagnostics, UsharpCodes.UiDeclarationShapeInvalid))
                    continue;
                var surfaceId = UsharpRecordJson.Str(record.Body, "surfaceId", string.Empty);
                var field = UsharpRecordJson.Str(record.Body, "field", string.Empty);
                if (string.IsNullOrWhiteSpace(surfaceId) || string.IsNullOrWhiteSpace(field))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: 缺 surfaceId/field 值", record.SourceFile, record.LineNumber));
                    continue;
                }
                if (!TryInt(record, "order", out var fieldOrder, diagnostics)) continue;
                if (!surfaces.TryGetValue(surfaceId, out var surface))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: 引用未声明 surfaceId='{surfaceId}'", record.SourceFile, record.LineNumber));
                    continue;
                }
                if (!surface.FieldIds.Add(field))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: surfaceId='{surfaceId}' field='{field}' 重复", record.SourceFile, record.LineNumber));
                    continue;
                }
                surface.Fields.Add((new JsonObject
                {
                    ["field"] = field,
                    ["slot"] = UsharpRecordJson.Str(record.Body, "slot", string.Empty),
                    ["labelLoc"] = UsharpRecordJson.Str(record.Body, "labelLoc", string.Empty),
                    ["kind"] = UsharpRecordJson.Str(record.Body, "kind", "text"),
                    ["primary"] = ParseBool(UsharpRecordJson.Str(record.Body, "primary", "false")),
                    ["order"] = fieldOrder,
                }, fieldOrder, field));
            }
            else if (string.Equals(record.Table, FilterTable, StringComparison.Ordinal))
            {
                if (!UsharpRecordJson.ReportUnparsedLines(record, diagnostics, UsharpCodes.UiDeclarationShapeInvalid))
                    continue;
                var surfaceId = UsharpRecordJson.Str(record.Body, "surfaceId", string.Empty);
                var field = UsharpRecordJson.Str(record.Body, "field", string.Empty);
                if (string.IsNullOrWhiteSpace(surfaceId) || string.IsNullOrWhiteSpace(field))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: 缺 surfaceId/field 值", record.SourceFile, record.LineNumber));
                    continue;
                }
                if (!TryInt(record, "order", out var filterOrder, diagnostics)) continue;
                if (!surfaces.TryGetValue(surfaceId, out var surface))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: 引用未声明 surfaceId='{surfaceId}'", record.SourceFile, record.LineNumber));
                    continue;
                }
                if (!surface.FilterIds.Add(field))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: surfaceId='{surfaceId}' filter='{field}' 重复", record.SourceFile, record.LineNumber));
                    continue;
                }
                surface.Filters.Add((new JsonObject
                {
                    ["field"] = field,
                    ["kind"] = UsharpRecordJson.Str(record.Body, "kind", "text"),
                    ["enumSource"] = UsharpRecordJson.Str(record.Body, "enumSource", string.Empty),
                    ["enumValues"] = UsharpRecordJson.Str(record.Body, "enumValues", string.Empty),
                    ["defaultValue"] = UsharpRecordJson.Str(record.Body, "defaultValue", string.Empty),
                    ["loc"] = UsharpRecordJson.Str(record.Body, "loc", string.Empty),
                    ["order"] = filterOrder,
                }, filterOrder, field));
            }
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
            return new UsharpDataSurfaceResult(null, null, diagnostics);

        var array = new JsonArray();
        foreach (var (id, _) in order.OrderBy(o => o.Order).ThenBy(o => o.Id, StringComparer.Ordinal))
        {
            var surface = surfaces[id];
            var fields = new JsonArray();
            foreach (var item in surface.Fields.OrderBy(f => f.Order).ThenBy(f => f.Field, StringComparer.Ordinal))
                fields.Add(item.Doc);
            var filters = new JsonArray();
            foreach (var item in surface.Filters.OrderBy(f => f.Order).ThenBy(f => f.Field, StringComparer.Ordinal))
                filters.Add(item.Doc);
            array.Add(new JsonObject
            {
                ["surfaceId"] = surface.SurfaceId,
                ["domain"] = UsharpRecordJson.Str(surface.Body, "domain", string.Empty),
                ["readModelId"] = UsharpRecordJson.Str(surface.Body, "readModelId", string.Empty),
                ["projection"] = UsharpRecordJson.Str(surface.Body, "projection", "list"),
                ["scopeKind"] = UsharpRecordJson.Str(surface.Body, "scopeKind", "workspace"),
                ["selectionMode"] = UsharpRecordJson.Str(surface.Body, "selectionMode", "none"),
                ["selectionSource"] = UsharpRecordJson.Str(surface.Body, "selectionSource", string.Empty),
                ["titleLoc"] = UsharpRecordJson.Str(surface.Body, "titleLoc", string.Empty),
                ["emptyLoc"] = UsharpRecordJson.Str(surface.Body, "emptyLoc", string.Empty),
                ["filterEmptyLoc"] = UsharpRecordJson.Str(surface.Body, "filterEmptyLoc", string.Empty),
                ["notReadyLoc"] = UsharpRecordJson.Str(surface.Body, "notReadyLoc", string.Empty),
                ["failedLoc"] = UsharpRecordJson.Str(surface.Body, "failedLoc", string.Empty),
                ["order"] = surface.Order,
                ["optional"] = ParseBool(UsharpRecordJson.Str(surface.Body, "optional", "true")),
                ["budgetMs"] = ParseInt(UsharpRecordJson.Str(surface.Body, "budgetMs", "2000"), 2000),
                ["fields"] = fields,
                ["filters"] = filters,
            });
        }

        var body = new JsonObject { ["schema"] = Schema, ["surfaces"] = array };
        var (json, hash) = UsharpRecordJson.SealFingerprint(body, UsharpRecordJson.CompactRelaxed, UsharpRecordJson.IndentedRelaxed);
        return new UsharpDataSurfaceResult(json, hash, diagnostics);
    }

    private sealed class SurfaceBuilder
    {
        public SurfaceBuilder(UsharpRecord body, string surfaceId, int order)
        {
            Body = body;
            SurfaceId = surfaceId;
            Order = order;
        }

        public UsharpRecord Body { get; }
        public string SurfaceId { get; }
        public int Order { get; }
        public HashSet<string> FieldIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FilterIds { get; } = new(StringComparer.Ordinal);
        public List<(JsonObject Doc, int Order, string Field)> Fields { get; } = new();
        public List<(JsonObject Doc, int Order, string Field)> Filters { get; } = new();
    }

    private static bool TryInt(UsharpRecordDecl record, string field, out int value, List<UsharpDiagnostic> diagnostics)
    {
        var text = UsharpRecordJson.Str(record.Body, field, string.Empty);
        if (int.TryParse(text, out value)) return true;
        diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
            $"[Record] {record.RecordId}: {field} 必须为整数（实际 '{text}'）", record.SourceFile, record.LineNumber));
        value = 0;
        return false;
    }

    private static bool ParseBool(string value)
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "1", StringComparison.Ordinal);

    private static int ParseInt(string value, int fallback)
        => int.TryParse(value, out var parsed) ? parsed : fallback;
}
