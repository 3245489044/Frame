using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Modules.Frameworks.BaseContextKernel;

public enum RuntimeEvidenceKind
{
    ToolResult = 0,
    File = 1,
    Verification = 2,
    Finding = 3,
    OpenQuestion = 4,
    Artifact = 5,
}

/// <summary>尚未归一化的原始运行时事件（由宿主从 journal/工具结果构造，Frame 保持零 IO）。</summary>
public sealed record RuntimeEventEnvelope(
    string TaskKey,
    string RunId,
    int Seq,
    string Kind,
    string? Tool = null,
    string? CallId = null,
    string? Summary = null,
    string? Digest = null,
    string PayloadJson = "{}",
    DateTimeOffset? AtUtc = null,
    string? PayloadRef = null);

/// <summary>运行期事件信封构造辅助：统一空 runId 回落、默认 kind/payload 与 payloadRef 生成。</summary>
public static class RuntimeEventEnvelopes
{
    public static RuntimeEventEnvelope Create(
        string taskKey,
        string runId,
        int seq,
        string? kind,
        string? tool,
        string? callId,
        string? summary,
        string? digest,
        string? payloadJson,
        DateTimeOffset? atUtc,
        string? eventsPath)
        => new(
            TaskKey: taskKey,
            RunId: string.IsNullOrWhiteSpace(runId) ? taskKey : runId,
            Seq: seq,
            Kind: kind ?? "event",
            Tool: tool,
            CallId: callId,
            Summary: summary,
            Digest: digest,
            PayloadJson: payloadJson ?? "{}",
            AtUtc: atUtc,
            PayloadRef: string.IsNullOrWhiteSpace(eventsPath)
                ? null
                : eventsPath + "#" + seq.ToString(CultureInfo.InvariantCulture));
}

/// <summary>规范化运行时事实：与具体工具格式解耦，供资产投影与蒸馏使用。</summary>
public sealed record RuntimeEvidence
{
    public required string EvidenceId { get; init; }
    public required string TaskKey { get; init; }
    public required string RunId { get; init; }
    public int Seq { get; init; }
    public RuntimeEvidenceKind Kind { get; init; }
    public string SourceKind { get; init; } = "runtime";
    public string? SourceRef { get; init; }
    public string? Tool { get; init; }
    public string? Path { get; init; }
    public string? Range { get; init; }
    public string? ContentDigest { get; init; }
    public string? SourceDigest { get; init; }
    public string? Summary { get; init; }
    public string? PayloadRef { get; init; }
    public bool? Ok { get; init; }
    public bool? Passed { get; init; }
    public int? ExitCode { get; init; }
    public string? VerificationKind { get; init; }
    public string? Command { get; init; }
    public bool Changed { get; init; }
    public double Confidence { get; init; } = 1.0;
    public string Verification { get; init; } = "unverified";
    public string? ModuleKey { get; init; }
    public string? Pack { get; init; }
    public string? FormId { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(EvidenceId)) throw new ArgumentException("runtime-evidence-id-empty");
        if (string.IsNullOrWhiteSpace(TaskKey)) throw new ArgumentException("runtime-evidence-task-empty");
        if (string.IsNullOrWhiteSpace(RunId)) throw new ArgumentException("runtime-evidence-run-empty");
        if (Seq < 0) throw new ArgumentOutOfRangeException(nameof(Seq));
        if (Confidence is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(Confidence));
        if (Kind == RuntimeEvidenceKind.File && string.IsNullOrWhiteSpace(Path))
            throw new ArgumentException("runtime-evidence-file-path-empty:" + EvidenceId);
    }

    public static string IdFor(string taskKey, string runId, int seq, string kind, string? discriminator)
    {
        var seed = $"{taskKey}\u001f{runId}\u001f{seq}\u001f{kind}\u001f{discriminator ?? string.Empty}";
        return "ev_" + global::Modules.Frameworks.BaseContextKernel.ContentDigest.ComputeUtf8(seed).Hex[..24];
    }
}

/// <summary>把某一类原始事件转换为规范化事实的端口；业务/工具适配器在宿主注册。</summary>
public interface IEvidenceNormalizer
{
    string Name { get; }

    IReadOnlyList<RuntimeEvidence> Normalize(RuntimeEventEnvelope envelope);
}

public sealed record EvidenceNormalizationResult(
    IReadOnlyList<RuntimeEvidence> Evidence,
    IReadOnlyList<string> Warnings);

/// <summary>归一化编排：逐事件调用已注册适配器，异常与空结果显式进入 warnings，不静默。</summary>
public sealed class EvidenceNormalizationPipeline
{
    private readonly IReadOnlyList<IEvidenceNormalizer> _normalizers;

    public EvidenceNormalizationPipeline(IEnumerable<IEvidenceNormalizer>? normalizers = null)
    {
        _normalizers = normalizers?.Where(n => n is not null).ToArray() ?? Array.Empty<IEvidenceNormalizer>();
    }

    public static EvidenceNormalizationPipeline CreateDefault()
        => new(new IEvidenceNormalizer[] { new GenericEvidenceNormalizer() });

    public EvidenceNormalizationResult Normalize(IEnumerable<RuntimeEventEnvelope> envelopes)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        var items = new List<RuntimeEvidence>();
        var warnings = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var emptyByKind = new Dictionary<string, int>(StringComparer.Ordinal);
        var emptyCount = 0;
        foreach (var envelope in envelopes)
        {
            if (envelope is null) continue;
            var produced = 0;
            foreach (var normalizer in _normalizers)
            {
                try
                {
                    var evidence = normalizer.Normalize(envelope);
                    if (evidence is null)
                    {
                        warnings.Add("normalizer-null:" + normalizer.Name + ":" + envelope.Seq);
                        continue;
                    }

                    foreach (var item in evidence)
                    {
                        if (item is null) continue;
                        try { item.Validate(); }
                        catch (Exception ex)
                        {
                            warnings.Add("evidence-invalid:" + normalizer.Name + ":" + envelope.Seq + ":" + ex.Message);
                            continue;
                        }

                        if (seen.Add(item.EvidenceId)) items.Add(item);
                        produced++;
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add("normalizer-exception:" + normalizer.Name + ":" + envelope.Seq + ":" +
                                 ex.GetType().Name + ":" + ex.Message);
                }
            }

            if (_normalizers.Count > 0 && produced == 0)
            {
                emptyCount++;
                var kind = string.IsNullOrWhiteSpace(envelope.Kind) ? "unknown" : envelope.Kind.Trim();
                emptyByKind[kind] = emptyByKind.TryGetValue(kind, out var count) ? count + 1 : 1;
            }
        }

        if (emptyCount > 0)
        {
            var kinds = string.Join(",", emptyByKind.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + p.Value));
            warnings.Add("evidence-empty:count=" + emptyCount + ":" + kinds);
        }

        return new EvidenceNormalizationResult(items, warnings);
    }
}

/// <summary>通用 JSON 探测：解析 fields.path / summary 或 output 中的文件记录，不依赖任何工具命名。</summary>
public static class EvidenceJsonProbe
{
    public sealed record FileRecord(string Path, bool? Ok, string? Digest);

    public static JsonObject? TryParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var trimmed = json!.Trim();
            if (!trimmed.StartsWith('{')) return null;
            return JsonNode.Parse(trimmed) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    public static JsonObject? Fields(RuntimeEventEnvelope envelope)
    {
        var root = TryParseObject(envelope.PayloadJson);
        return root?["fields"] as JsonObject;
    }

    public static string? Str(JsonObject? obj, string name)
    {
        if (obj is null || !obj.TryGetPropertyValue(name, out var node) || node is null) return null;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<string>(out var text)) return text;
                if (value.TryGetValue<int>(out var i)) return i.ToString(CultureInfo.InvariantCulture);
                if (value.TryGetValue<long>(out var l)) return l.ToString(CultureInfo.InvariantCulture);
                if (value.TryGetValue<bool>(out var b)) return b ? "true" : "false";
                return node.ToJsonString();
            }
            return node.ToJsonString();
        }
        catch
        {
            return null;
        }
    }

    public static bool? Bool(JsonObject? obj, string name)
    {
        if (obj is null || !obj.TryGetPropertyValue(name, out var node) || node is null) return null;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<bool>(out var b)) return b;
                if (value.TryGetValue<int>(out var i)) return i != 0;
                if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed)) return parsed;
            }
        }
        catch { }
        return null;
    }

    public static int? Int(JsonObject? obj, string name)
    {
        if (obj is null || !obj.TryGetPropertyValue(name, out var node) || node is null) return null;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<int>(out var i)) return i;
                if (value.TryGetValue<long>(out var l)) return (int)l;
                if (value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            }
        }
        catch { }
        return null;
    }

    public static IReadOnlyList<string> StringArray(JsonObject? obj, string name)
    {
        var result = new List<string>();
        if (obj is null || !obj.TryGetPropertyValue(name, out var node) || node is null) return result;
        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                var text = item?.ToString();
                if (!string.IsNullOrWhiteSpace(text) && !result.Contains(text!, StringComparer.Ordinal))
                    result.Add(text!.Trim());
            }
        }
        else
        {
            var text = node.ToString();
            foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var item = part.Trim();
                if (item.Length > 0 && !result.Contains(item, StringComparer.Ordinal)) result.Add(item);
            }
        }

        return result;
    }

    public static IReadOnlyList<FileRecord> ReadFileRecords(RuntimeEventEnvelope envelope, JsonObject? fields)
    {
        var result = new List<FileRecord>();
        void Add(FileRecord record)
        {
            if (string.IsNullOrWhiteSpace(record.Path)) return;
            var path = record.Path.Trim();
            if (path.Length > 500 || path.Contains('\n')) return;
            if (result.Any(r => string.Equals(r.Path, path, StringComparison.Ordinal))) return;
            result.Add(record with { Path = path });
        }

        void ParseNode(JsonNode? node)
        {
            if (node is null) return;
            if (node is JsonArray array)
            {
                foreach (var item in array)
                {
                    if (item is JsonObject obj)
                    {
                        var path = Str(obj, "path") ?? Str(obj, "file") ?? Str(obj, "filePath") ?? Str(obj, "file_path");
                        var ok = Bool(obj, "ok") ?? Bool(obj, "success");
                        var digest = Str(obj, "digest") ?? Str(obj, "contentDigest");
                        if (!string.IsNullOrWhiteSpace(path)) Add(new FileRecord(path!, ok, digest));
                    }
                    else if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                    {
                        Add(new FileRecord(text, null, null));
                    }
                }
                return;
            }

            if (node is JsonObject single)
            {
                var files = single["files"] ?? single["items"];
                if (files is JsonArray or JsonObject)
                {
                    ParseNode(files);
                }

                var path = Str(single, "path") ?? Str(single, "file") ?? Str(single, "filePath") ?? Str(single, "file_path")
                    ?? TryExtractPathFromCommand(single);
                var ok = Bool(single, "ok") ?? Bool(single, "success");
                var digest = Str(single, "digest") ?? Str(single, "contentDigest");
                if (!string.IsNullOrWhiteSpace(path)) Add(new FileRecord(path!, ok, digest));
            }
        }

        ParseJsonText(envelope.Summary, ParseNode);
        if (fields is not null)
        {
            var singlePath = Str(fields, "path") ?? Str(fields, "file") ?? Str(fields, "filePath")
                ?? Str(fields, "file_path") ?? Str(fields, "artifactPath");
            var singleOk = Bool(fields, "ok") ?? Bool(fields, "success");
            var singleDigest = Str(fields, "digest") ?? Str(fields, "contentDigest");
            if (!string.IsNullOrWhiteSpace(singlePath)) Add(new FileRecord(singlePath!, singleOk, singleDigest));
            foreach (var key in new[] { "files", "readFiles", "changedFiles", "artifacts" })
            {
                if (!fields.TryGetPropertyValue(key, out var raw) || raw is null) continue;
                if (raw is JsonArray || raw is JsonObject) ParseNode(raw);
                else if (raw is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                        Add(new FileRecord(part.Trim(), null, null));
                }
            }

            if (fields.TryGetPropertyValue("output", out var output) && output is not null)
            {
                if (output is JsonValue value && value.TryGetValue<string>(out var text)) ParseJsonText(text, ParseNode);
                else if (output is JsonArray or JsonObject) ParseNode(output);
            }
        }

        return result;
    }

    private static string? TryExtractPathFromCommand(JsonObject obj)
    {
        var query = Str(obj, "query");
        if (!string.IsNullOrWhiteSpace(query))
        {
            var trimmed = query!.Trim();
            var colon = trimmed.IndexOf(':');
            if (colon > 0)
            {
                var verb = trimmed[..colon].Trim().ToLowerInvariant();
                if (verb is "edit" or "write" or "create" or "save" or "delete" or "remove")
                {
                    var path = trimmed[(colon + 1)..].Trim().Trim('"', '\'');
                    if (path.Length is > 0 and <= 500 && !path.Contains('\n')) return path;
                }
            }
        }

        var result = Str(obj, "result");
        if (!string.IsNullOrWhiteSpace(result))
        {
            foreach (var prefix in new[]
                     {
                         "File created successfully at:", "File updated successfully at:",
                         "File written successfully at:", "File saved successfully at:",
                         "File deleted successfully at:",
                     })
            {
                var idx = result!.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                var path = result[(idx + prefix.Length)..].Trim().Split('\n')[0].Trim().Trim('"', '\'');
                if (path.Length is > 0 and <= 500) return path;
            }
        }

        return null;
    }

    private static void ParseJsonText(string? text, Action<JsonNode?> consume)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var trimmed = text!.Trim();
        if (!(trimmed.StartsWith('[') || trimmed.StartsWith('{'))) return;
        try { consume(JsonNode.Parse(trimmed)); }
        catch { }
    }
}

/// <summary>
/// 通用事件归一化器：从事件字段与工具结果 JSON 中提取文件/验证/产物/发现/未决/原始工具结果。
/// 只做确定性解析，不调用 LLM。
/// </summary>
public sealed class GenericEvidenceNormalizer : IEvidenceNormalizer
{
    public string Name => "generic";

    public IReadOnlyList<RuntimeEvidence> Normalize(RuntimeEventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var result = new List<RuntimeEvidence>();
        var lowerKind = (envelope.Kind ?? string.Empty).Trim().ToLowerInvariant();
        var lowerTool = (envelope.Tool ?? string.Empty).Trim().ToLowerInvariant();
        var fields = EvidenceJsonProbe.Fields(envelope);
        var sourceRef = !string.IsNullOrWhiteSpace(envelope.CallId)
            ? envelope.CallId!
            : envelope.Seq.ToString(CultureInfo.InvariantCulture);
        var moduleKey = EvidenceJsonProbe.Str(fields, "moduleKey") ?? EvidenceJsonProbe.Str(fields, "module");
        var pack = EvidenceJsonProbe.Str(fields, "pack") ?? EvidenceJsonProbe.Str(fields, "packId");
        var formId = EvidenceJsonProbe.Str(fields, "formId");
        var explicitTags = EvidenceJsonProbe.StringArray(fields, "tags");
        var records = EvidenceJsonProbe.ReadFileRecords(envelope, fields);
        var digest = !string.IsNullOrWhiteSpace(envelope.Digest)
            ? envelope.Digest!
            : ContentDigest.ComputeUtf8(envelope.Summary ?? sourceRef).ToString();
        var tags = BuildTags(lowerKind, lowerTool, moduleKey, pack, formId, explicitTags);
        var summary = TrimSummary(envelope.Summary);

        RuntimeEvidence Make(RuntimeEvidenceKind kind, string discriminator, string? path = null, bool? ok = null,
            string? contentDigest = null, string? sourceDigest = null, string verification = "unverified",
            double confidence = 0.9, bool changed = false, string? command = null, bool? passed = null,
            int? exitCode = null, string? verificationKind = null, string? text = null)
            => new()
            {
                EvidenceId = RuntimeEvidence.IdFor(envelope.TaskKey, envelope.RunId, envelope.Seq, kind.ToString(),
                    discriminator),
                TaskKey = envelope.TaskKey,
                RunId = envelope.RunId,
                Seq = envelope.Seq,
                Kind = kind,
                SourceKind = "event",
                SourceRef = sourceRef,
                Tool = envelope.Tool,
                Path = path,
                ContentDigest = contentDigest ?? digest,
                SourceDigest = sourceDigest,
                Summary = text ?? summary,
                PayloadRef = envelope.PayloadRef,
                Ok = ok,
                Passed = passed,
                ExitCode = exitCode,
                VerificationKind = verificationKind,
                Command = command,
                Changed = changed,
                Confidence = confidence,
                Verification = verification,
                ModuleKey = moduleKey,
                Pack = pack,
                FormId = formId,
                Tags = tags,
            };

        if (lowerKind.Contains("tool-result"))
        {
            result.Add(Make(RuntimeEvidenceKind.ToolResult, "tool-result", ok: EvidenceJsonProbe.Bool(fields, "ok"),
                verification: "unverified", confidence: 1.0, text: envelope.Summary));
        }

        var readContext = lowerKind.Contains("read") || lowerTool.Contains("read") || lowerTool.Contains("snapshot")
            || lowerKind.Contains("tool-result") && lowerTool.Contains("file");
        if ((readContext || records.Count > 0) && (lowerTool.Contains("read") || lowerKind.Contains("read")
            || lowerKind.Contains("tool-result") && records.Count > 0))
        {
            foreach (var record in records)
            {
                if (record.Ok == false) continue;
                var path = record.Path;
                var fileDigest = record.Digest ?? digest;
                result.Add(Make(RuntimeEvidenceKind.File, "file:" + path, path: path, ok: record.Ok ?? true,
                    contentDigest: fileDigest, sourceDigest: record.Digest, verification: "observed",
                    confidence: 0.9, changed: false));
            }
        }

        var writeContext = lowerKind.Contains("artifact") || lowerKind.Contains("document")
            || lowerTool.Contains("write") || lowerTool.Contains("edit") || lowerTool.Contains("create")
            || lowerKind.Contains("tool-result") && lowerTool.Contains("write");
        if (writeContext)
        {
            if (records.Count > 0)
            {
                foreach (var record in records)
                {
                    if (record.Ok == false) continue;
                    result.Add(Make(RuntimeEvidenceKind.Artifact, "artifact:" + record.Path, path: record.Path,
                        ok: record.Ok ?? true, contentDigest: record.Digest ?? digest,
                        sourceDigest: record.Digest, verification: "candidate", confidence: 0.85,
                        changed: true));
                }
            }
            else if (lowerKind.Contains("artifact") || lowerKind.Contains("document"))
            {
                result.Add(Make(RuntimeEvidenceKind.Artifact, "artifact", verification: "candidate", confidence: 0.8));
            }
        }

        var command = EvidenceJsonProbe.Str(fields, "verificationCommand") ?? EvidenceJsonProbe.Str(fields, "command");
        var explicitVerification = fields is not null && (fields.ContainsKey("verificationCommand")
            || fields.ContainsKey("verificationExitCode") || fields.ContainsKey("verificationKind"));
        var kindVerification = lowerKind.Contains("verif") || lowerTool.Contains("verif");
        if (lowerKind.Contains("tool-result") && !string.IsNullOrWhiteSpace(command)
            && (explicitVerification || kindVerification || LooksLikeVerificationCommand(command)))
        {
            var exitCode = EvidenceJsonProbe.Int(fields, "verificationExitCode") ?? EvidenceJsonProbe.Int(fields, "exitCode");
            var passed = EvidenceJsonProbe.Bool(fields, "verificationOk") ?? EvidenceJsonProbe.Bool(fields, "ok")
                ?? (exitCode.HasValue ? exitCode.Value == 0 : null);
            var verificationKind = EvidenceJsonProbe.Str(fields, "verificationKind")
                ?? (kindVerification ? envelope.Kind : "command");
            result.Add(Make(RuntimeEvidenceKind.Verification, "verification:" + command, path: records.Count > 0 ? records[0].Path : null,
                ok: passed, contentDigest: digest, verification: passed == true ? "verified" : passed == false ? "failed" : "candidate",
                confidence: 1.0, command: command, passed: passed, exitCode: exitCode, verificationKind: verificationKind,
                text: command + " :: " + (summary ?? string.Empty)));
        }
        else if (kindVerification && lowerKind != "verification.recorded" && !lowerKind.Contains("tool-result"))
        {
            result.Add(Make(RuntimeEvidenceKind.Verification, "verification", ok: EvidenceJsonProbe.Bool(fields, "ok"),
                verification: EvidenceJsonProbe.Bool(fields, "ok") == true ? "verified"
                    : EvidenceJsonProbe.Bool(fields, "ok") == false ? "failed" : "candidate",
                confidence: 0.9, command: command, verificationKind: envelope.Kind));
        }

        if (lowerKind.Contains("finding"))
        {
            result.Add(Make(RuntimeEvidenceKind.Finding, "finding:" + (summary ?? sourceRef),
                contentDigest: digest, verification: "candidate", confidence: 0.7));
        }

        if (lowerKind.Contains("question") || lowerKind.Contains("ask"))
        {
            result.Add(Make(RuntimeEvidenceKind.OpenQuestion, "question:" + (summary ?? sourceRef),
                contentDigest: digest, verification: "candidate", confidence: 0.6));
        }

        return result;
    }

    private static bool LooksLikeVerificationCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        var lower = command!.ToLowerInvariant();
        foreach (var token in new[] { "test", "build", "tsc", "verify", "lint", "vitest", "jest", "playwright", "browser", "cdp" })
        {
            if (lower.Contains(token, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static List<string> BuildTags(string kindLower, string toolLower, string? moduleKey,
        string? pack, string? formId, IReadOnlyList<string>? explicitTags)
    {
        var tags = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var text = value!.Trim();
            if (text.Length > 80) return;
            if (!tags.Contains(text, StringComparer.OrdinalIgnoreCase)) tags.Add(text);
        }

        if (kindLower.Contains("tool-result")) Add("tool_result");
        Add(toolLower);
        Add(moduleKey);
        Add(pack);
        Add(formId);
        if (explicitTags is not null)
        {
            foreach (var tag in explicitTags) Add(tag);
        }

        return tags;
    }

    private static string? TrimSummary(string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary)) return null;
        var text = summary!.Trim();
        return text.Length <= 2000 ? text : text[..2000];
    }
}
