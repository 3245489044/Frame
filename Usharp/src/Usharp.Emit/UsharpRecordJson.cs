#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FrameworkAbstractions.Serialization;
using Plate.DslMethod.Usharp;
using Plate.JsonMethod.Utilities;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>记录值 → JSON 的取值助手（发射器共用；只读，不做语义校验）。</summary>
internal static class UsharpRecordJson
{
    /// <summary>紧凑 JSON（默认转义；UI Program / Interpretation / Surface 的既有口径）。</summary>
    internal static readonly JsonSerializerOptions CompactDefault = new() { WriteIndented = false };

    /// <summary>紧凑 JSON（宽松编码；UI Declaration / Workspace 的既有口径）。</summary>
    internal static readonly JsonSerializerOptions CompactRelaxed = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>缩进 JSON（宽松编码；UI Declaration / Workspace 的既有输出口径）。</summary>
    internal static readonly JsonSerializerOptions IndentedRelaxed = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    internal static string Str(UsharpRecord record, string name, string fallback)
        => record.TryGet(name, out var v) && v is UsharpScalar { Kind: not UsharpScalarKind.Null } s
            ? s.Text : fallback;

    internal static string? StrOrNull(UsharpRecord record, string name)
        => record.TryGet(name, out var v) && v is UsharpScalar { Kind: not UsharpScalarKind.Null } s
            ? s.Text : null;

    internal static bool Bool(UsharpRecord record, string name, bool fallback)
        => TryBool(record, name, fallback, out var value) ? value : fallback;

    /// <summary>
    /// <summary>整数读取：缺省/非法 ⇒ <paramref name="fallback"/>（调用方须自行判红，禁把非法当有效值）。</summary>
    internal static int Int(UsharpRecord record, string name, int fallback)
        => record.TryGet(name, out var raw)
           && raw is UsharpScalar { Kind: not UsharpScalarKind.Bool } scalar
           && int.TryParse(scalar.Text, out var parsed)
            ? parsed : fallback;
    /// 严格读取布尔：缺省 ⇒ <paramref name="fallback"/> 且返回 true；
    /// 显式 null/字符串/数字或非法布尔文本 ⇒ 返回 false，由调用方诊断，禁止静默当成 false。
    /// </summary>
    internal static bool TryBool(UsharpRecord record, string name, bool fallback, out bool value)
    {
        value = fallback;
        if (!record.TryGet(name, out var raw)) return true;
        if (raw is not UsharpScalar { Kind: UsharpScalarKind.Bool } scalar
            || !bool.TryParse(scalar.Text, out var parsed)) return false;

        value = parsed;
        return true;
    }

    /// <summary>报告一条记录的全部未解析续行；同一行只在这里报一次，归因到声明文件/行。</summary>
    internal static bool ReportUnparsedLines(
        UsharpRecordDecl record, List<UsharpDiagnostic> diagnostics, string code)
    {
        foreach (var line in record.UnparsedLines)
        {
            diagnostics.Add(UsharpDiagnosticFactory.Create(code,
                $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'",
                record.SourceFile, record.LineNumber));
        }

        return record.UnparsedLines.Count == 0;
    }

    /// <summary>业务键首次写入才加入；重复键诊断并返回 false，禁止索引器静默 LastWins。</summary>
    internal static bool TryAddUnique(
        JsonObject target,
        string key,
        JsonNode? value,
        UsharpRecordDecl record,
        string subject,
        string code,
        List<UsharpDiagnostic> diagnostics)
    {
        if (target.TryAdd(key, value)) return true;

        diagnostics.Add(UsharpDiagnosticFactory.Create(code,
            $"[Record] {record.RecordId}: {subject}业务键 '{key}' 重复声明（必须唯一，禁止后者覆盖前者）",
            record.SourceFile, record.LineNumber));
        return false;
    }

    /// <summary>
    /// 正文 JSON → SHA256 小写 hex；哈希范围仅由传入的正文与序列化选项决定。
    /// 未指定选项时与 Surface 运行期 canonicalizer 同源。
    /// </summary>
    internal static string Fingerprint(JsonObject body, JsonSerializerOptions? compact = null)
        => compact is null ? CanonicalJson.HashOf(body) : Fingerprint(body.ToJsonString(compact));

    /// <summary>已序列化正文 → SHA256 小写 hex。</summary>
    internal static string Fingerprint(string compactJson)
        => CanonicalJson.HashUtf8(compactJson);

    /// <summary>
    /// 生成正文指纹并插回文档。<paramref name="fingerprintIndex"/> = 1 表示 UI/Workspace/Surface
    /// 既有「schema 后插指纹」；-1 表示 Interpretation 既有「指纹置于末尾」。
    /// </summary>
    internal static (string Json, string Fingerprint) SealFingerprint(
        JsonObject body,
        JsonSerializerOptions? compact = null,
        JsonSerializerOptions? output = null,
        int fingerprintIndex = 1)
    {
        var compactJson = body.ToJsonString(compact);
        var hash = compact is null ? Fingerprint(body) : Fingerprint(compactJson);

        // 直接在原节点上插回，避免额外 parse 往返改变数字等节点的既有输出表示。
        if (fingerprintIndex < 0) body["fingerprint"] = hash;
        else body.Insert(fingerprintIndex, "fingerprint", hash);
        return (body.ToJsonString(output), hash);
    }

    /// <summary>字段是否被显式写过（含显式空串）——用于区分「显式声明为空」与「没声明」。</summary>
    internal static bool Has(UsharpRecord record, string name)
        => record.TryGet(name, out var v) && v is UsharpScalar { Kind: not UsharpScalarKind.Null };

    internal static IReadOnlyList<string> StrList(UsharpRecord record, string name)
    {
        var list = new List<string>();
        if (record.TryGet(name, out var v) && v is UsharpList items)
        {
            foreach (var item in items.Items)
            {
                if (item is UsharpScalar { Kind: UsharpScalarKind.String } s && s.Text.Length > 0)
                {
                    list.Add(s.Text);
                }
            }
        }

        return list;
    }

    internal static UsharpList? List(UsharpRecord record, string name)
        => record.TryGet(name, out var v) && v is UsharpList items ? items : null;

    internal static JsonArray Array(IReadOnlyList<string> values) => JsonCollections.Array(values);

    internal static JsonObject Props(UsharpRecord record)
    {
        var node = new JsonObject();
        foreach (var pair in record.Fields)
        {
            if (pair.Value is UsharpScalar { Kind: not UsharpScalarKind.Null } scalar)
            {
                var flag = BoolText(scalar);
                node[pair.Key] = flag.HasValue
                    ? JsonValue.Create(flag.Value)
                    : JsonValue.Create(scalar.Text);
            }
        }

        return node;
    }

    private static bool? BoolText(UsharpScalar scalar)
        => scalar.Kind == UsharpScalarKind.Bool
            ? string.Equals(scalar.Text, "true", StringComparison.OrdinalIgnoreCase)
            : null;
}
