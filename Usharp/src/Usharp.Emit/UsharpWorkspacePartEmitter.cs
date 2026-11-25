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

/// <summary>一次工作台分区声明发射的产物：<c>workspace-parts-v1</c> JSON + 内容指纹 + 诊断。</summary>
public sealed record UsharpWorkspacePartResult(
    string? Json,
    string? Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 工作台两部分声明（<c>Config\ui\workspace-parts.ushar</c>）→ 中立 JSON。
/// <para>真源 = <c>[Record] part_*</c>（<c>table=WorkspacePart</c>）；本发射器只做结构投影，语义合法性由门禁判。</para>
/// <para>指纹 = <c>{schema,parts}</c> 紧凑 JSON 的 SHA256；序列化使用宽松编码（中文原样）。</para>
/// </summary>
public static class UsharpWorkspacePartEmitter
{
    /// <summary>产物 schema 哨兵（唯一权威）。</summary>
    public const string Schema = "workspace-parts-v3";

    /// <summary>记录前缀（<c>[Record] part_&lt;name&gt;</c>）。</summary>
    public const string RecordPrefix = "part_";

    /// <summary>声明的唯一合法表名。</summary>
    public const string Table = "WorkspacePart";

    /// <summary>承载面矩阵记录前缀（<c>[Record] surface_&lt;focus&gt;</c>）。</summary>
    public const string SurfaceRecordPrefix = "surface_";

    /// <summary>承载面矩阵表名。</summary>
    public const string SurfaceTable = "WorkspaceSurface";

    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions Indented = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    /// <summary>发射工作台分区声明（缺表/无记录/无法解析的字段行 ⇒ 不产出）。</summary>
    public static UsharpWorkspacePartResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";

        if (!compilation.Tables.Any(t => string.Equals(t.TableId, Table, StringComparison.Ordinal)))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"工作台分区声明不可产出：未找到 [Table] {Table}", file, 1));
            return new UsharpWorkspacePartResult(null, null, diagnostics);
        }

        var parts = new List<(JsonObject Doc, int Order, string Part)>();
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(RecordPrefix, StringComparison.Ordinal)) continue;

            if (!string.Equals(record.Table, Table, StringComparison.Ordinal))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: table 必须为 {Table}（实际 '{record.Table}'）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            var part = UsharpRecordJson.Str(record.Body, "part", string.Empty);
            if (string.IsNullOrWhiteSpace(part))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 part 值", record.SourceFile, record.LineNumber));
                continue;
            }

            var orderText = UsharpRecordJson.Str(record.Body, "order", string.Empty);
            if (!int.TryParse(orderText, out var order))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: order 必须为整数（实际 '{orderText}'）", record.SourceFile, record.LineNumber));
                continue;
            }

            parts.Add((BuildPart(record.Body, part, order), order, part));
        }

        // 承载面矩阵（surface_*）：与 parts 同一编译单元、同一产物文件（禁第二套声明管线）。
        var surfaces = new List<(JsonObject Doc, int Order)>();
        var surfaceKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(SurfaceRecordPrefix, StringComparison.Ordinal)) continue;

            if (!string.Equals(record.Table, SurfaceTable, StringComparison.Ordinal))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: table 必须为 {SurfaceTable}（实际 '{record.Table}'）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            var focus = UsharpRecordJson.Str(record.Body, "focus", string.Empty);
            if (string.IsNullOrWhiteSpace(focus))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 focus 值", record.SourceFile, record.LineNumber));
                continue;
            }

            var orderText = UsharpRecordJson.Str(record.Body, "order", string.Empty);
            if (!int.TryParse(orderText, out var surfaceOrder))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: order 必须为整数（实际 '{orderText}'）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var face = UsharpRecordJson.Str(record.Body, "face", string.Empty);
            if (string.IsNullOrWhiteSpace(face))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 face 值（受控词 view|code|db）", record.SourceFile, record.LineNumber));
                continue;
            }

            if (!surfaceKeys.Add(focus + "." + face))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: (focus,face)=({focus},{face}) 重复声明（矩阵双真值）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            surfaces.Add((new JsonObject
            {
                ["focus"] = focus,
                ["face"] = face,
                ["surfaces"] = UsharpRecordJson.Str(record.Body, "surfaces", string.Empty),
                ["order"] = surfaceOrder,
            }, surfaceOrder));
        }

        if (parts.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"工作台分区声明不可产出：未找到任何 [Record] {RecordPrefix}*", file, 1));
            return new UsharpWorkspacePartResult(null, null, diagnostics);
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
        {
            return new UsharpWorkspacePartResult(null, null, diagnostics);
        }

        var ordered = parts
            .OrderBy(p => p.Order)
            .ThenBy(p => p.Part, StringComparer.Ordinal)
            .ToList();

        var partsArray = new JsonArray();
        foreach (var part in ordered) partsArray.Add(part.Doc);

        var surfacesArray = new JsonArray();
        foreach (var surface in surfaces
                     .OrderBy(s => s.Order)
                     .ThenBy(s => s.Doc["focus"]!.GetValue<string>(), StringComparer.Ordinal)
                     .ThenBy(s => s.Doc["face"]!.GetValue<string>(), StringComparer.Ordinal))
            surfacesArray.Add(surface.Doc);

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["parts"] = partsArray,
            // 承载面矩阵（focus → surfaces 集）：空集 = 声明缺失，运行期 fail-closed（由门禁判，不在此补默认）。
            ["surfaces"] = surfacesArray,
        };

        var compactJson = body.ToJsonString(Compact);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(compactJson))).ToLowerInvariant();

        var document = JsonNode.Parse(compactJson)!.AsObject();
        document.Insert(1, "fingerprint", hash);

        return new UsharpWorkspacePartResult(document.ToJsonString(Indented), hash, diagnostics);
    }

    private static JsonObject BuildPart(UsharpRecord body, string part, int order) => new()
    {
        ["part"] = part,
        ["level"] = UsharpRecordJson.Str(body, "level", string.Empty),
        ["kind"] = UsharpRecordJson.Str(body, "kind", string.Empty),
        ["source"] = UsharpRecordJson.Str(body, "source", string.Empty),
        ["edge"] = UsharpRecordJson.Str(body, "edge", string.Empty),
        ["placement"] = UsharpRecordJson.Str(body, "placement", string.Empty),
        ["select"] = UsharpRecordJson.Str(body, "select", string.Empty),
        ["edit"] = UsharpRecordJson.Str(body, "edit", string.Empty),
        ["region"] = UsharpRecordJson.Str(body, "region", string.Empty),
        ["order"] = order,
        ["expanded"] = UsharpRecordJson.Str(body, "expanded", string.Empty),
        ["titleLoc"] = UsharpRecordJson.Str(body, "titleLoc", string.Empty),
        ["emptyLoc"] = UsharpRecordJson.Str(body, "emptyLoc", string.Empty),
        // focus/projection 为领域扩展列（声明驱动）：缺失 ⇒ 空串，运行期按迁移规则推导并落诊断。
        ["focus"] = UsharpRecordJson.Str(body, "focus", string.Empty),
        ["projection"] = UsharpRecordJson.Str(body, "projection", string.Empty),
    };

}
