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

/// <summary>一次轴声明发射的产物：<c>ui-axis-v1</c> JSON + 内容指纹 + 诊断。</summary>
public sealed record UsharpUiAxisResult(
    string? Json,
    string? Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 轴声明（<c>Config\ui\ui-axis.ushar</c>）→ 中立 JSON。
/// <para>真源 = <c>[Record] axis_*</c>（<c>table=UiAxis</c>）；本发射器只做结构投影（同键重复/缺值 ⇒ 不产出）。</para>
/// <para>轴项词只出现在声明面：发射器与产物只认 axis / id / facets（零领域词）。</para>
/// </summary>
public static class UsharpUiAxisEmitter
{
    /// <summary>产物 schema 哨兵（唯一权威）。</summary>
    public const string Schema = "ui-axis-v1";

    /// <summary>记录前缀（<c>[Record] axis_&lt;axis&gt;_&lt;id&gt;</c>）。</summary>
    public const string RecordPrefix = "axis_";

    /// <summary>声明的唯一合法表名。</summary>
    public const string Table = "UiAxis";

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

    /// <summary>发射轴声明（缺表/无记录/同轴同 id 重复 ⇒ 不产出）。</summary>
    /// <param name="compilation">声明编译结果。</param>
    public static UsharpUiAxisResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";

        if (!compilation.Tables.Any(t => string.Equals(t.TableId, Table, StringComparison.Ordinal)))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"轴声明不可产出：未找到 [Table] {Table}", file, 1));
            return new UsharpUiAxisResult(null, null, diagnostics);
        }

        var rows = new List<(JsonObject Doc, int Order, string Axis, string Id)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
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

            var axis = UsharpRecordJson.Str(record.Body, "axis", string.Empty);
            var id = UsharpRecordJson.Str(record.Body, "id", string.Empty);
            if (string.IsNullOrWhiteSpace(axis) || string.IsNullOrWhiteSpace(id))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 axis/id（轴项身份必填）", record.SourceFile, record.LineNumber));
                continue;
            }

            var orderText = UsharpRecordJson.Str(record.Body, "order", string.Empty);
            if (!int.TryParse(orderText, out var order))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: order 必须为整数（实际 '{orderText}'）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!seen.Add(axis + "." + id))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: (axis,id)=({axis},{id}) 重复声明（同一轴项双真值）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            rows.Add((new JsonObject
            {
                ["axis"] = axis,
                ["id"] = id,
                ["order"] = order,
                ["parent"] = UsharpRecordJson.Str(record.Body, "parent", string.Empty),
                ["facets"] = Facets(record.Body),
            }, order, axis, id));
        }

        if (rows.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"轴声明不可产出：未找到任何 [Record] {RecordPrefix}*", file, 1));
            return new UsharpUiAxisResult(null, null, diagnostics);
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
        {
            return new UsharpUiAxisResult(null, null, diagnostics);
        }

        var ordered = rows
            .OrderBy(r => r.Axis, StringComparer.Ordinal)
            .ThenBy(r => r.Order)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        var rowsArray = new JsonArray();
        foreach (var row in ordered) rowsArray.Add(row.Doc);

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["rows"] = rowsArray,
        };

        var compactJson = body.ToJsonString(Compact);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(compactJson))).ToLowerInvariant();

        var document = JsonNode.Parse(compactJson)!.AsObject();
        document.Insert(1, "fingerprint", hash);

        return new UsharpUiAxisResult(document.ToJsonString(Indented), hash, diagnostics);
    }

    /// <summary>facet 集（<c>facets = { name = "value" }</c>；标量原样，嵌套结构忽略）。</summary>
    private static JsonObject Facets(UsharpRecord body)
    {
        var node = new JsonObject();
        if (!body.TryGet("facets", out var value) || value is not UsharpRecord facets) return node;

        foreach (var pair in facets.Fields)
        {
            if (pair.Value is UsharpScalar { Kind: not UsharpScalarKind.Null } scalar)
            {
                node[pair.Key] = scalar.Kind == UsharpScalarKind.Bool
                    ? JsonValue.Create(string.Equals(scalar.Text, "true", StringComparison.OrdinalIgnoreCase))
                    : JsonValue.Create(scalar.Text);
            }
        }

        return node;
    }
}
