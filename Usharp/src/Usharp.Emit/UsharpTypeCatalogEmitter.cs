#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Usharp.Semantics;

namespace Usharp.Emit;

/// <summary>类型目录发射产物（agent-types-v1 + 诊断）。</summary>
public sealed record UsharpTypeCatalogResult(
    string? Json, IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// <c>[Record] agent_type_*</c> → <c>{schema, types}</c>（纯投影）。
/// <para>
/// 三件套强制：<c>carrier</c>（声明载体）/ <c>validator</c>（判据）/ <c>values</c>（值集）缺一 ⇒ 不产出；
/// 另要求 <c>layer</c> / <c>writer</c> / <c>owner</c> 非空（01 §0.5 Z2/Z3 的结构事实）。
/// 本发射器不定义第二套 schema 语法：记录仍由 <c>[Table] AgentType</c> + <c>[Record]</c> 承载。
/// </para>
/// </summary>
public static class UsharpTypeCatalogEmitter
{
    public const string Schema = "agent-types-v1";
    public const string Table = "AgentType";
    public const string RecordPrefix = "agent_type_";

    private static readonly string[] RequiredFields =
    {
        "layer", "carrier", "writer", "validator", "owner"
    };

    public static UsharpTypeCatalogResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var diagnostics = new List<UsharpDiagnostic>();
        var types = new JsonObject();

        foreach (var record in compilation.Records)
        {
            var id = record.RecordId;
            if (!id.StartsWith(RecordPrefix, StringComparison.Ordinal)) continue;

            var body = record.Body;
            var typeId = UsharpRecordJson.Str(body, "type_id", id[RecordPrefix.Length..]);
            var file = record.SourceFile;
            var line = record.LineNumber;

            if (types.ContainsKey(typeId))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpDiagnosticCatalog.AgentTypeNotProducible,
                    $"类型 '{typeId}' 重复登记（同一事实单实现）", file, line));
                continue;
            }

            var values = UsharpRecordJson.StrList(body, "values");
            var missing = RequiredFields
                .Where(field => UsharpRecordJson.Str(body, field, string.Empty).Length == 0)
                .ToList();
            if (values.Count == 0) missing.Add("values");
            if (missing.Count > 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpDiagnosticCatalog.AgentTypeNotProducible,
                    $"类型 '{typeId}' 缺三件套字段：[{string.Join(", ", missing)}]（无判据=文本，不入库）",
                    file, line));
                continue;
            }

            types[typeId] = new JsonObject
            {
                ["layer"] = UsharpRecordJson.Str(body, "layer", string.Empty),
                ["carrier"] = UsharpRecordJson.Str(body, "carrier", string.Empty),
                ["writer"] = UsharpRecordJson.Str(body, "writer", string.Empty),
                ["validator"] = UsharpRecordJson.Str(body, "validator", string.Empty),
                ["owner"] = UsharpRecordJson.Str(body, "owner", string.Empty),
                ["values"] = UsharpRecordJson.Array(values),
            };
        }

        if (types.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpDiagnosticCatalog.AgentTypeNotProducible,
                $"类型目录不可产出：无 [Record] {RecordPrefix}*（首条类型未登记）",
                compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)", 1));
            return new UsharpTypeCatalogResult(null, diagnostics);
        }

        return new UsharpTypeCatalogResult(
            new JsonObject { ["schema"] = Schema, ["types"] = types }.ToJsonString(),
            diagnostics);
    }
}
