using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Plate.DslMethod.Usharp;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>一次工作台文本槽声明发射的产物：<c>workspace-texts-v1</c> JSON + 内容指纹 + 诊断。</summary>
public sealed record UsharpWorkspaceTextResult(
    string? Json,
    string? Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 工作台文本槽声明（<c>Config\ui\workspace-texts.ushar</c>）→ 中立 JSON。
/// <para>真源 = <c>[Record] text_*</c>（<c>table=WorkspaceText</c>）；本发射器只做结构投影，出口闭合性由门禁判。</para>
/// <para>指纹 = <c>{schema,texts}</c> 紧凑 JSON 的 SHA256；序列化使用宽松编码（中文原样）。</para>
/// </summary>
public static class UsharpWorkspaceTextEmitter
{
    /// <summary>产物 schema 哨兵（唯一权威）。</summary>
    public const string Schema = "workspace-texts-v1";

    /// <summary>记录前缀（<c>[Record] text_&lt;name&gt;</c>）。</summary>
    public const string RecordPrefix = "text_";

    /// <summary>声明的唯一合法表名。</summary>
    public const string Table = "WorkspaceText";

    /// <summary>发射工作台文本槽声明（缺表/无记录/字段无法解析 ⇒ 不产出）。</summary>
    public static UsharpWorkspaceTextResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";

        if (!compilation.Tables.Any(t => string.Equals(t.TableId, Table, StringComparison.Ordinal)))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"工作台文本槽声明不可产出：未找到 [Table] {Table}", file, 1));
            return new UsharpWorkspaceTextResult(null, null, diagnostics);
        }

        var texts = new List<(JsonObject Doc, int Order, string Part, string Slot)>();
        var textKeys = new HashSet<(string Part, string Slot)>();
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

            if (!UsharpRecordJson.ReportUnparsedLines(
                    record, diagnostics, UsharpCodes.UiDeclarationShapeInvalid)) continue;

            var part = UsharpRecordJson.Str(record.Body, "part", string.Empty);
            var slot = UsharpRecordJson.Str(record.Body, "slot", string.Empty);
            if (string.IsNullOrWhiteSpace(part) || string.IsNullOrWhiteSpace(slot))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 part/slot 值", record.SourceFile, record.LineNumber));
                continue;
            }

            var orderText = UsharpRecordJson.Str(record.Body, "order", string.Empty);
            if (!int.TryParse(orderText, out var order))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: order 必须为整数（实际 '{orderText}'）", record.SourceFile, record.LineNumber));
                continue;
            }

            if (!textKeys.Add((part, slot)))
            {
                diagnostics.Add(UsharpDiagnosticFactory.Create(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: (part,slot)=({part},{slot}) 重复声明（文本槽必须唯一）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!UsharpRecordJson.TryBool(record.Body, "edit", false, out _))
            {
                diagnostics.Add(UsharpDiagnosticFactory.Create(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: edit 必须为布尔 true/false（实际 '{UsharpRecordJson.Str(record.Body, "edit", string.Empty)}'）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            texts.Add((BuildText(record.Body, part, slot, order), order, part, slot));
        }

        if (texts.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"工作台文本槽声明不可产出：未找到任何 [Record] {RecordPrefix}*", file, 1));
            return new UsharpWorkspaceTextResult(null, null, diagnostics);
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
            return new UsharpWorkspaceTextResult(null, null, diagnostics);

        var ordered = texts
            .OrderBy(t => t.Part, StringComparer.Ordinal)
            .ThenBy(t => t.Order)
            .ThenBy(t => t.Slot, StringComparer.Ordinal)
            .ToList();

        var textsArray = new JsonArray();
        foreach (var text in ordered) textsArray.Add(text.Doc);

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["texts"] = textsArray,
        };

        var (json, hash) = UsharpRecordJson.SealFingerprint(
            body, UsharpRecordJson.CompactRelaxed, UsharpRecordJson.IndentedRelaxed);
        return new UsharpWorkspaceTextResult(json, hash, diagnostics);
    }

    private static JsonObject BuildText(UsharpRecord body, string part, string slot, int order)
    {
        var edit = UsharpRecordJson.Bool(body, "edit", false);
        return new JsonObject
        {
            ["part"] = part,
            ["slot"] = slot,
            ["kind"] = UsharpRecordJson.Str(body, "kind", string.Empty),
            ["source"] = UsharpRecordJson.Str(body, "source", string.Empty),
            ["edit"] = edit,
            // 可编辑范围（声明列必须进产物：否则「声明可写」在运行期不可读 ⇒ 假声明）。
            ["editScope"] = UsharpRecordJson.Str(body, "editScope", string.Empty),
            ["reason"] = UsharpRecordJson.Str(body, "reason", string.Empty),
            ["gesture"] = UsharpRecordJson.Str(body, "gesture", edit ? "dblclick" : "none"),
            ["pointer"] = UsharpRecordJson.Str(body, "pointer", string.Empty),
            ["command"] = UsharpRecordJson.Str(body, "command", string.Empty),
            ["order"] = order,
        };
    }
}
