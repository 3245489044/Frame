using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>一次解释面发射的产物：唯一产物 JSON + 内容指纹 + 发射期诊断。</summary>
/// <param name="Json">规范化 JSON（<c>null</c> ⇒ 不可产出，原因见诊断）。</param>
/// <param name="Fingerprint">产物内容指纹（SHA256 小写 hex；覆盖除 fingerprint 外的全部列）。</param>
/// <param name="Diagnostics">发射期诊断（error &gt; 0 ⇒ 不产出）。</param>
public sealed record UsharpInterpretationResult(
    string? Json,
    string Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 帧解释声明面（<c>[Config] Interpretation.*</c> + <c>[Config] DataClassification</c>）→ 中立 JSON
/// （<c>context-interpretation-v1</c>）。
/// <para>
/// 纪律：① 全部词表/行值来自声明面，本发射器零领域字面量（kind 列表取自 <c>[KeyLexicon] RecognizedKind</c>）；
/// ② 行序 = 声明序；产出用 <see cref="JsonObject"/> 保插入序（同输入两次输出逐字节相同）；
/// ③ 缺列/多列/重复行/轴 token 未声明 ⇒ 诊断 + 不产出（禁静默兜底）。
/// </para>
/// </summary>
public static class UsharpInterpretationEmitter
{
    private const string AdapterPrefix = "Interpretation.adapters.";
    private const string SchemaPath = "Interpretation.schema";
    private const string ConstraintsPath = "Interpretation.constraints";
    private const string SelectorsPath = "Interpretation.selectors";
    private const string RoundShapePrefix = "Interpretation.roundShape.";
    private const string DataClassificationPath = "DataClassification";

    /// <summary>adapter 行必填列（列名封闭集：多列/缺列都判红）。</summary>
    private static readonly string[] RequiredAdapterFields =
    {
        "class", "family", "presentation", "surface", "anchor", "archive", "views", "fold",
        "terminal", "wire", "csg_type", "csg_slot", "round", "ref", "data", "persist",
    };

    private static readonly string[] OptionalAdapterFields = { "constraints", "visible", "class_non_terminal" };

    /// <summary>发射解释面产物；不可产出 ⇒ <see cref="UsharpInterpretationResult.Json"/> = null。</summary>
    /// <param name="compilation">声明编译结果（唯一编译点产物）。</param>
    /// <param name="sourceFingerprint">声明源指纹（新鲜度对账）。</param>
    /// <param name="generatorVersion">生成器版本标记。</param>
    public static UsharpInterpretationResult Emit(
        UsharpCompilation compilation, string? sourceFingerprint = null, string? generatorVersion = null)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var schema = Find(compilation, SchemaPath);
        if (schema is null)
        {
            diagnostics.Add(UsharpDiagnostic.Error(
                UsharpDiagnosticCatalog.InterpretationNotProducible,
                "[Config] Interpretation.schema 缺失（解释面无法定版）", "(compilation)", 1));
            return new UsharpInterpretationResult(null, string.Empty, diagnostics);
        }

        var agent = schema.Entry("agent") ?? "default";
        var version = schema.Entry("version") ?? "context-interpretation-v1";

        // ---- adapter 行（按 agent+kind 分组，声明序；同 agent+kind 重复 ⇒ error）----
        // E-18：多 agent 不再静默丢弃 —— 每个 agent 的 adapter 行都参与产出。
        var adapters = new Dictionary<string, List<(string Kind, UsharpConfigDecl Decl)>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var config in compilation.Configs)
        {
            if (!config.Path.StartsWith(AdapterPrefix, StringComparison.Ordinal)) continue;

            var rest = config.Path[AdapterPrefix.Length..];
            var dot = rest.IndexOf('.');
            if (dot <= 0 || dot == rest.Length - 1)
            {
                diagnostics.Add(UsharpDiagnostic.Error(
                    UsharpDiagnosticCatalog.InterpretationAdapterFieldInvalid,
                    $"[Config] {config.Path}: 须形如 Interpretation.adapters.<agent>.<kind>", config.SourceFile, config.LineNumber));
                continue;
            }

            var adapterAgent = rest[..dot];
            var kind = rest[(dot + 1)..];
            if (!adapters.TryGetValue(adapterAgent, out var rows))
                adapters[adapterAgent] = rows = new List<(string, UsharpConfigDecl)>();

            if (!seen.Add(adapterAgent + "\u001f" + kind))
            {
                diagnostics.Add(UsharpDiagnostic.Error(
                    UsharpDiagnosticCatalog.InterpretationAdapterDuplicate,
                    $"[Config] {config.Path}: 同 agent+kind 重复声明（一条 kind 恰一行）", config.SourceFile, config.LineNumber));
                continue;
            }

            rows.Add((kind, config));
        }

        var timeAxis = Lexicon(compilation, "TimeAxis");
        var spaceAxis = Lexicon(compilation, "SpaceAxis");
        var semanticAxis = Lexicon(compilation, "SemanticAxis");
        var declaredKinds = Lexicon(compilation, "RecognizedKind");

        // ---- 缺行判据：主 agent 必须覆盖已声明 kind ----
        foreach (var kind in declaredKinds)
        {
            var covered = adapters.TryGetValue(agent, out var agentRows)
                          && agentRows.Any(r => string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase));
            if (!covered)
            {
                diagnostics.Add(UsharpDiagnostic.Error(
                    UsharpDiagnosticCatalog.InterpretationAdapterMissing,
                    $"kind '{kind}' 缺 adapter 提议行（Interpretation.adapters.{agent}.{kind}）", schema.SourceFile, schema.LineNumber));
            }
        }

        // ---- 行内列校验 + 轴 token 校验（逐 agent）----
        var parsedByAgent = new Dictionary<string, List<(string Kind, Dictionary<string, string> Fields)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in adapters)
        {
            var parsed = new List<(string Kind, Dictionary<string, string> Fields)>();
            foreach (var (kind, decl) in pair.Value)
            {
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in decl.Entries) fields[entry.Key] = entry.Value;

                foreach (var required in RequiredAdapterFields)
                {
                    if (!fields.ContainsKey(required) || string.IsNullOrWhiteSpace(fields[required]))
                    {
                        diagnostics.Add(UsharpDiagnostic.Error(
                            UsharpDiagnosticCatalog.InterpretationAdapterFieldInvalid,
                            $"[Config] {decl.Path}: 缺必填列 '{required}'", decl.SourceFile, decl.LineNumber));
                    }
                }

                foreach (var key in fields.Keys)
                {
                    if (!RequiredAdapterFields.Contains(key, StringComparer.Ordinal) &&
                        !OptionalAdapterFields.Contains(key, StringComparer.Ordinal))
                    {
                        diagnostics.Add(UsharpDiagnostic.Error(
                            UsharpDiagnosticCatalog.InterpretationAdapterFieldInvalid,
                            $"[Config] {decl.Path}: 未声明列 '{key}'", decl.SourceFile, decl.LineNumber));
                    }
                }

                // E-05：非法布尔 ⇒ US8502 + 不产出（禁静默归 false）。
                ValidateBool(fields, "archive", decl, diagnostics);
                ValidateBool(fields, "persist", decl, diagnostics);

                if (fields.TryGetValue("data", out var data)) ValidateData(data, timeAxis, spaceAxis, semanticAxis, decl, diagnostics);
                parsed.Add((kind, fields));
            }

            parsedByAgent[pair.Key] = parsed;
        }

        // ---- illegal 组合（DataClassification.Illegal.*）----
        var illegal = new List<string>();
        var dataClassDecl = Find(compilation, DataClassificationPath);
        if (dataClassDecl is null)
        {
            diagnostics.Add(UsharpDiagnostic.Error(
                UsharpDiagnosticCatalog.InterpretationNotProducible,
                "[Config] DataClassification 缺失（T/S/M 词表/生命周期不可定版）；已声明 Config："
                + string.Join(",", compilation.Configs.Select(c => c.Path)), schema.SourceFile, schema.LineNumber));
        }
        else
        {
            foreach (var entry in dataClassDecl.Entries)
            {
                if (!entry.Key.StartsWith("Illegal.", StringComparison.Ordinal)) continue;
                if (!IsIllegalShape(entry.Value))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(
                        UsharpDiagnosticCatalog.InterpretationIllegalShapeInvalid,
                        $"[Config] {dataClassDecl.Path}: 非法组合 '{entry.Value}' 形态不可解析", dataClassDecl.SourceFile, dataClassDecl.LineNumber));
                    continue;
                }

                illegal.Add(entry.Value);
            }
        }

        var constraints = Find(compilation, ConstraintsPath);
        var selectors = Find(compilation, SelectorsPath);

        // E-18：每个产出的 agent 都必须有轮次形状（不再只检查主 agent）。
        foreach (var adapterAgent in adapters.Keys)
        {
            if (Find(compilation, RoundShapePrefix + adapterAgent) is null)
            {
                diagnostics.Add(UsharpDiagnostic.Error(
                    UsharpDiagnosticCatalog.InterpretationNotProducible,
                    $"[Config] {RoundShapePrefix}{adapterAgent} 缺失（轮次形状不可判定）", schema.SourceFile, schema.LineNumber));
            }
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
        {
            return new UsharpInterpretationResult(null, string.Empty, diagnostics);
        }

        // ---- 组装产物（插入序 = 文档列序）----
        var root = new JsonObject
        {
            ["schema"] = version,
            ["agent"] = agent,
            ["generatorVersion"] = generatorVersion ?? "usharp-interpretation/1",
            ["sourceFingerprint"] = sourceFingerprint ?? string.Empty,
        };

        var agents = new JsonObject();
        var agentOrder = new List<string>();
        if (parsedByAgent.ContainsKey(agent)) agentOrder.Add(agent);
        agentOrder.AddRange(parsedByAgent.Keys.Where(key => !string.Equals(key, agent, StringComparison.OrdinalIgnoreCase)));

        foreach (var agentKey in agentOrder)
        {
            var pair = parsedByAgent[agentKey];
            var kindsNode = new JsonObject();
            foreach (var (kind, fields) in pair)
            {
                var row = new JsonObject
                {
                    ["class"] = fields["class"],
                    ["family"] = fields["family"],
                    ["presentation"] = fields["presentation"],
                    ["surface"] = fields["surface"],
                    ["anchor"] = fields["anchor"],
                    ["archive"] = BoolOf(fields["archive"]),
                    ["views"] = Csv(fields["views"]),
                    ["fold"] = fields["fold"],
                    ["terminal"] = fields["terminal"],
                    ["wire"] = fields["wire"],
                    ["csg"] = new JsonObject
                    {
                        ["type"] = fields["csg_type"],
                        ["slot"] = fields["csg_slot"],
                    },
                    ["round"] = fields["round"],
                    ["ref"] = fields["ref"],
                    ["constraints"] = Csv(fields.TryGetValue("constraints", out var cs) ? cs : string.Empty),
                    ["data"] = fields["data"],
                };

                if (fields.TryGetValue("class_non_terminal", out var classNonTerminal)
                    && !string.IsNullOrWhiteSpace(classNonTerminal))
                {
                    row["classNonTerminal"] = classNonTerminal;
                }

                if (fields.TryGetValue("visible", out var visible)) row["visible"] = visible;
                kindsNode[kind] = row;
            }

            agents[agentKey] = new JsonObject
            {
                ["kinds"] = kindsNode,
                ["roundShape"] = Entries(Find(compilation, RoundShapePrefix + agentKey)!),
            };
        }

        root["agents"] = agents;

        var primaryRows = parsedByAgent.TryGetValue(agent, out var primary)
            ? primary
            : new List<(string Kind, Dictionary<string, string> Fields)>();

        root["axes"] = BuildAxes(primaryRows);
        root["dataClasses"] = new JsonObject
        {
            ["T"] = new JsonArray(timeAxis.Select(static v => (JsonNode)v).ToArray()),
            ["S"] = new JsonArray(spaceAxis.Select(static v => (JsonNode)v).ToArray()),
            ["M"] = new JsonArray(semanticAxis.Select(static v => (JsonNode)v).ToArray()),
            ["illegal"] = new JsonArray(illegal.Select(static v => (JsonNode)v).ToArray()),
        };
        root["adapters"] = BuildDataAdapters(agent, primaryRows);
        root["lifecycle"] = BuildLifecycle(dataClassDecl);
        // E-11/E-12：声明面 Storage.* / Ref.* / Semantic.* 必须进入产物（禁「声明了但没人读」）。
        root["storage"] = BuildFlat(dataClassDecl, "Storage.");
        root["ref"] = BuildFlat(dataClassDecl, "Ref.");
        root["semantic"] = BuildNested(dataClassDecl, "Semantic.");
        root["selectors"] = selectors is null ? new JsonObject() : Entries(selectors);
        root["constraints"] = constraints is null ? new JsonObject() : Entries(constraints);

        var body = root.ToJsonString();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))
            .ToLower(CultureInfo.InvariantCulture);
        root["fingerprint"] = fingerprint;

        return new UsharpInterpretationResult(root.ToJsonString(), fingerprint, diagnostics);
    }

    private static UsharpConfigDecl? Find(UsharpCompilation compilation, string path)
        => compilation.Configs.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.Ordinal));

    private static IReadOnlyList<string> Lexicon(UsharpCompilation compilation, string name)
        => compilation.KeyLexicons.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.Ordinal))?.Values
           ?? Array.Empty<string>();

    private static bool BoolOf(string value)
        => bool.TryParse(value, out var parsed) && parsed;

    /// <summary>布尔列必须显式 <c>true</c>/<c>false</c>（E-05：非法值不得静默归 false）。</summary>
    private static void ValidateBool(
        IReadOnlyDictionary<string, string> fields, string key, UsharpConfigDecl decl, List<UsharpDiagnostic> diagnostics)
    {
        if (!fields.TryGetValue(key, out var value)) return;
        if (bool.TryParse(value, out _)) return;

        diagnostics.Add(UsharpDiagnostic.Error(
            UsharpDiagnosticCatalog.InterpretationAdapterFieldInvalid,
            $"[Config] {decl.Path}: 列 '{key}' 非布尔（值 '{value}'；须 true/false）", decl.SourceFile, decl.LineNumber));
    }

    /// <summary>声明面 <c>&lt;prefix&gt;&lt;key&gt; = value</c> 平面段（E-11/E-12：声明值必须进产物）。</summary>
    private static JsonObject BuildFlat(UsharpConfigDecl? decl, string prefix)
    {
        var node = new JsonObject();
        if (decl is null) return node;

        foreach (var entry in decl.Entries)
        {
            if (!entry.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            node[entry.Key[prefix.Length..]] = entry.Value;
        }

        return node;
    }

    /// <summary>声明面 <c>&lt;prefix&gt;a.b = value</c> 嵌套段（如 <c>Semantic.terminal.consumer</c>）。</summary>
    private static JsonObject BuildNested(UsharpConfigDecl? decl, string prefix)
    {
        var root = new JsonObject();
        if (decl is null) return root;

        foreach (var entry in decl.Entries)
        {
            if (!entry.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var path = entry.Key[prefix.Length..]
                .Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (path.Length == 0) continue;

            var current = root;
            for (var i = 0; i < path.Length - 1; i++)
            {
                if (current[path[i]] is not JsonObject next)
                    current[path[i]] = next = new JsonObject();
                current = next;
            }

            current[path[^1]] = entry.Value;
        }

        return root;
    }

    private static JsonArray Csv(string value)
        => new(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static v => (JsonNode)v).ToArray());

    private static JsonObject Entries(UsharpConfigDecl config)
    {
        var node = new JsonObject();
        foreach (var entry in config.Entries) node[entry.Key] = entry.Value;
        return node;
    }

    private static JsonObject BuildAxes(IReadOnlyList<(string Kind, Dictionary<string, string> Fields)> rows)
    {
        var order = new[] { "purpose", "func", "life", "prov", "trust", "ref", "channel", "role", "visibility" };
        var axes = new JsonObject();
        foreach (var axis in order)
        {
            var values = new List<string>();
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, fields) in rows)
            {
                foreach (var token in fields["class"].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var dot = token.IndexOf('.');
                    if (dot <= 0 || !string.Equals(token[..dot], axis, StringComparison.Ordinal)) continue;
                    var value = token[(dot + 1)..];
                    if (set.Add(value)) values.Add(value);
                }
            }

            // E-06：空轴不输出（不留「看着像有」的空列；NoSilentOutlet 的例外 ① 由声明面 applicable 判定）。
            if (values.Count > 0)
            {
                axes[axis] = new JsonArray(values.Select(static v => (JsonNode)v).ToArray());
            }
        }

        return axes;
    }

    private static JsonObject BuildDataAdapters(
        string agent, IReadOnlyList<(string Kind, Dictionary<string, string> Fields)> rows)
    {
        var node = new JsonObject();
        foreach (var (kind, fields) in rows)
        {
            var parts = fields["data"].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var t = ValueOf(parts, "T.");
            var s = ValueOf(parts, "S.");
            var m = ValueOf(parts, "M.");
            node[kind] = new JsonObject
            {
                ["persist"] = BoolOf(fields["persist"]),
                ["T"] = t,
                ["S"] = s,
                ["M"] = m,
                ["telemetry"] = string.Equals(t, "instant", StringComparison.Ordinal) &&
                                string.Equals(m, "none", StringComparison.Ordinal),
                ["agent"] = agent,
            };
        }

        return node;
    }

    private static JsonObject BuildLifecycle(UsharpConfigDecl? dataClass)
    {
        var node = new JsonObject();
        if (dataClass is null) return node;

        foreach (var entry in dataClass.Entries)
        {
            if (!entry.Key.StartsWith("Lifecycle.", StringComparison.Ordinal)) continue;
            var rest = entry.Key["Lifecycle.".Length..];
            var dot = rest.IndexOf('.');
            if (dot <= 0) continue;
            var t = rest[..dot];
            var field = rest[(dot + 1)..];
            if (node[t] is not JsonObject lifecycle) node[t] = lifecycle = new JsonObject();
            lifecycle[field] = entry.Value;
        }

        return node;
    }

    private static string ValueOf(IReadOnlyList<string> parts, string prefix)
    {
        foreach (var part in parts)
        {
            if (part.StartsWith(prefix, StringComparison.Ordinal)) return part[prefix.Length..];
        }

        return string.Empty;
    }

    private static void ValidateData(
        string data, IReadOnlyList<string> timeAxis, IReadOnlyList<string> spaceAxis, IReadOnlyList<string> semanticAxis,
        UsharpConfigDecl decl, List<UsharpDiagnostic> diagnostics)
    {
        var parts = data.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
        {
            diagnostics.Add(UsharpDiagnostic.Error(
                UsharpDiagnosticCatalog.InterpretationAxisTokenUnknown,
                $"[Config] {decl.Path}: data 须形如 T.x|S.y|M.z", decl.SourceFile, decl.LineNumber));
            return;
        }

        var t = ValueOf(parts, "T.");
        var s = ValueOf(parts, "S.");
        var m = ValueOf(parts, "M.");
        if (!timeAxis.Contains(t, StringComparer.Ordinal))
        {
            diagnostics.Add(UsharpDiagnostic.Error(
                UsharpDiagnosticCatalog.InterpretationAxisTokenUnknown,
                $"[Config] {decl.Path}: T token '{t}' 未在 [KeyLexicon] TimeAxis 声明", decl.SourceFile, decl.LineNumber));
        }

        // E-20：S 轴提议值白名单精确匹配（禁 StartsWith 放行 file-or-dirXYZ）。
        if (!s.Equals("file-or-dir-or-internal", StringComparison.Ordinal)
            && !spaceAxis.Contains(s, StringComparer.Ordinal))
        {
            diagnostics.Add(UsharpDiagnostic.Error(
                UsharpDiagnosticCatalog.InterpretationAxisTokenUnknown,
                $"[Config] {decl.Path}: S token '{s}' 未在 [KeyLexicon] SpaceAxis 声明", decl.SourceFile, decl.LineNumber));
        }

        // M 轴派生提议值白名单精确匹配（禁 Contains("-if-") 放行任意拼写）。
        if (!semanticAxis.Contains(m, StringComparer.Ordinal)
            && !m.Equals("terminal-if-terminal-else-dialogue", StringComparison.Ordinal))
        {
            diagnostics.Add(UsharpDiagnostic.Error(
                UsharpDiagnosticCatalog.InterpretationAxisTokenUnknown,
                $"[Config] {decl.Path}: M token '{m}' 未在 [KeyLexicon] SemanticAxis 声明", decl.SourceFile, decl.LineNumber));
        }
    }

    /// <summary>非法组合形态：<c>T.x+M.y</c> / <c>S.x+Refs.empty</c>（值可含 <c>*</c> 与 <c>!=</c>）。</summary>
    private static bool IsIllegalShape(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return false;
        return IsAtom(parts[0]) && IsAtom(parts[1]);

        static bool IsAtom(string part)
            => part.StartsWith("T.", StringComparison.Ordinal)
               || part.StartsWith("S.", StringComparison.Ordinal)
               || part.StartsWith("M.", StringComparison.Ordinal)
               || part.StartsWith("Refs.", StringComparison.Ordinal)
               || string.Equals(part, "persist", StringComparison.Ordinal);
    }
}
