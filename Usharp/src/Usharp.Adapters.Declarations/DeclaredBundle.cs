using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// <b>冻结声明产物读取器</b>（G1）：从**嵌入资源**读 <see cref="DeclaredBundleBuilder"/> 产出的 JSON
/// （manifest 为运行期唯一消费面；round-spec / reference-schema 落盘供门禁与漂移比对，按需可再嵌入），
/// 提供运行期零磁盘、零编译、零目录枚举的声明事实源。
/// <para>
/// 消费方（<c>WorkflowFunctionRefValidator</c> / <c>DeclaredVocabulary</c>）一律经本类读产物，
/// 不再各自 <c>UsharpCompilation.Compile</c>（收敛见方案 §4.1）。
/// </para>
/// <para>缺件语义：未装载（<see cref="IsLoaded"/>=false）而非抛 —— 失败姿态统一由 <c>IDeclarationGate</c>（G3）裁决，
/// 本类不自持策略。</para>
/// </summary>
public sealed class DeclaredBundle
{
    /// <summary>manifest 嵌入资源逻辑名（csproj <c>LogicalName</c> 须与此一致）。</summary>
    public const string ManifestResourceName = "DeclaredBundle.Manifest";

    /// <summary>round-spec 嵌入资源逻辑名。</summary>
    public const string RoundSpecResourceName = "DeclaredBundle.RoundSpec";

    /// <summary>reference-schema 嵌入资源逻辑名。</summary>
    public const string ReferenceSchemaResourceName = "DeclaredBundle.ReferenceSchema";

    /// <summary>未装载空实例（嵌入资源缺省；不伪造事实）。</summary>
    public static readonly DeclaredBundle Empty = new(string.Empty, string.Empty, string.Empty, false, false);

    /// <summary>顶层清单 JSON（camelCase；schema/fingerprint/flows/nodes/functions/ports）。</summary>
    public string ManifestJson { get; }

    /// <summary>逐 <c>[Flow]</c> 骨架链 JSON（flowId → chain）。</summary>
    public string RoundSpecJson { get; }

    /// <summary>引用词表 Schema JSON。</summary>
    public string ReferenceSchemaJson { get; }

    /// <summary>
    /// 关键资源是否完整可用（manifest + round-spec + reference-schema 均存在且 JSON 可解析，
    /// manifest 的 schema/fingerprint/flows 结构有效）。false ⇒ 调用方按既定门控回退磁盘/编译。
    /// </summary>
    public bool IsLoaded { get; }

    /// <summary>关键资源是否齐全且有效；含义同 <see cref="IsLoaded"/>，供新调用方显式表达。</summary>
    public bool IsComplete => IsLoaded;

    /// <summary>是否曾发现部分资源或读取/解析错误（区别于完全未装载的 <see cref="Empty"/>）。</summary>
    public bool IsPartial { get; }

    /// <summary>资源缺失、损坏或结构无效的原因；完整实例为空数组。</summary>
    public IReadOnlyList<string> LoadErrors { get; }

    /// <summary>首条装载错误（无错误为 null）；兼容只需单个原因的宿主。</summary>
    public string? LoadError => LoadErrors.Count == 0 ? null : LoadErrors[0];

    /// <summary>源指纹（从 manifest 解析；缺省空串）。</summary>
    public string SourceFingerprint { get; }

    private DeclaredBundle(
        string manifestJson, string roundSpecJson, string referenceSchemaJson,
        bool isLoaded, bool isPartial, IReadOnlyList<string>? loadErrors = null)
    {
        ManifestJson = manifestJson ?? string.Empty;
        RoundSpecJson = roundSpecJson ?? string.Empty;
        ReferenceSchemaJson = referenceSchemaJson ?? string.Empty;
        IsLoaded = isLoaded;
        IsPartial = isPartial;
        LoadErrors = loadErrors ?? Array.Empty<string>();
        SourceFingerprint = ExtractFingerprint(ManifestJson);
    }

    /// <summary>从程序集嵌入资源装载（缺件 ⇒ <see cref="Empty"/> 语义，返回未装载实例）。</summary>
    /// <param name="assembly">承载产物的程序集（缺省 = 本类所在程序集）。</param>
    public static DeclaredBundle Load(Assembly? assembly = null)
    {
        assembly ??= typeof(DeclaredBundle).Assembly;

        var errors = new List<string>();
        var manifest = ReadResource(assembly, ManifestResourceName, errors);
        var roundSpec = ReadResource(assembly, RoundSpecResourceName, errors);
        var referenceSchema = ReadResource(assembly, ReferenceSchemaResourceName, errors);

        var any = manifest is not null || roundSpec is not null || referenceSchema is not null;
        if (!any && errors.Count == 0) return Empty;

        // 嵌入运行期按设计只携带 manifest；round-spec/schema 是磁盘门禁资产，不要求嵌入。
        if (manifest is null) errors.Add($"关键嵌入资源缺失：{ManifestResourceName}。");
        ValidateManifest(manifest, errors);
        ValidateOptionalJson(roundSpec, "DeclaredBundle.RoundSpec", errors);
        ValidateOptionalJson(referenceSchema, "DeclaredBundle.ReferenceSchema", errors);
        var complete = any && errors.Count == 0 && !string.IsNullOrWhiteSpace(manifest);
        return new DeclaredBundle(
            manifest ?? string.Empty, roundSpec ?? string.Empty, referenceSchema ?? string.Empty,
            complete, any && !complete, errors);
    }

    /// <summary>从磁盘目录装载（开发态 / 重生成产物：读取 <see cref="DeclaredBundleBuilder"/> 的三份文件名）。</summary>
    /// <param name="directory">产物目录。</param>
    public static DeclaredBundle LoadFromDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return Empty;

        var manifestPath = Path.Combine(directory, DeclaredBundleBuilder.ManifestFileName);
        var roundSpecPath = Path.Combine(directory, DeclaredBundleBuilder.RoundSpecFileName);
        var schemaPath = Path.Combine(directory, DeclaredBundleBuilder.ReferenceSchemaFileName);
        if (!File.Exists(manifestPath) && !File.Exists(roundSpecPath) && !File.Exists(schemaPath))
            return Empty;

        var errors = new List<string>();
        var manifest = ReadFileIfExists(manifestPath, errors);
        var roundSpec = ReadFileIfExists(roundSpecPath, errors);
        var referenceSchema = ReadFileIfExists(schemaPath, errors);

        var any = manifest is not null || roundSpec is not null || referenceSchema is not null;
        var complete = ValidateResources(manifest, roundSpec, referenceSchema, errors);
        return new DeclaredBundle(
            manifest ?? string.Empty, roundSpec ?? string.Empty, referenceSchema ?? string.Empty,
            complete, any && !complete, errors);
    }

    /// <summary>解析 manifest 顶层 JSON（未装载 / 非法 ⇒ null）。</summary>
    public JsonDocument? ParseManifest()
    {
        if (string.IsNullOrWhiteSpace(ManifestJson)) return null;
        try { return JsonDocument.Parse(ManifestJson); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// 取词表（G4）：空间号 → 坐标名表 —— C# 侧词表字面量的**单一读取口**（替代散落字面量）。
    /// <para>未装载 / 空间未命中 ⇒ 空表（调用方按既定门控回退，不自持策略）。</para>
    /// </summary>
    /// <param name="spaceId">空间号（如 <c>HierarchyRef</c> / <c>PlacementRef</c>）。</param>
    public IReadOnlyList<string> Vocabulary(string spaceId)
    {
        if (string.IsNullOrWhiteSpace(spaceId)) return Array.Empty<string>();

        using var doc = ParseManifest();
        if (doc is null) return Array.Empty<string>();
        if (!doc.RootElement.TryGetProperty("vocabulary", out var vocab) || vocab.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        foreach (var space in vocab.EnumerateArray())
        {
            if (!space.TryGetProperty("space", out var s)
                || !string.Equals(s.GetString(), spaceId, StringComparison.Ordinal)) continue;
            if (!space.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            var result = new List<string>();
            foreach (var k in keys.EnumerateArray())
            {
                var v = k.GetString();
                if (!string.IsNullOrWhiteSpace(v)) result.Add(v!);
            }
            return result;
        }
        return Array.Empty<string>();
    }

    /// <summary>manifest 中的一条 <c>[Fragment]</c> 声明（运行期增益归因/期望的唯一读取面）。</summary>
    /// <param name="Id">片段 id。</param>
    /// <param name="Kind">片段种类。</param>
    /// <param name="Component">增益分量（M|T|C；未声明 ⇒ null）。</param>
    /// <param name="Expected">期望数据增益（未声明 ⇒ 0 = 无承诺）。</param>
    /// <param name="Read">读绑定。</param>
    /// <param name="Write">写绑定。</param>
    /// <param name="Effect">效果闭集值。</param>
    /// <param name="Inports">入端口。</param>
    /// <param name="Outports">出端口。</param>
    public sealed record DeclaredFragment(
        string Id, string Kind, string? Component, int Expected, string? Read, string? Write, string? Effect,
        IReadOnlyList<string> Inports, IReadOnlyList<string> Outports);

    /// <summary>
    /// 取全部 <c>[Fragment]</c> 声明（类型级）。
    /// <para>未装载 / 非法 / 无该段 ⇒ 空表（调用方按无声明处理，不伪造分量/期望）。</para>
    /// </summary>
    public IReadOnlyList<DeclaredFragment> Fragments()
    {
        using var doc = ParseManifest();
        if (doc is null) return Array.Empty<DeclaredFragment>();
        if (!doc.RootElement.TryGetProperty("fragments", out var fragments) || fragments.ValueKind != JsonValueKind.Array)
            return Array.Empty<DeclaredFragment>();

        var result = new List<DeclaredFragment>();
        foreach (var fragment in fragments.EnumerateArray())
        {
            var id = fragment.TryGetProperty("id", out var idValue) ? idValue.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;

            var kind = fragment.TryGetProperty("kind", out var kindValue) ? kindValue.GetString() ?? string.Empty : string.Empty;
            var component = fragment.TryGetProperty("component", out var componentValue) ? componentValue.GetString() : null;
            var expected = fragment.TryGetProperty("expected", out var expectedValue) && expectedValue.TryGetInt32(out var e) ? e : 0;
            var read = fragment.TryGetProperty("read", out var readValue) ? readValue.GetString() : null;
            var write = fragment.TryGetProperty("write", out var writeValue) ? writeValue.GetString() : null;
            var effect = fragment.TryGetProperty("effect", out var effectValue) ? effectValue.GetString() : null;

            result.Add(new DeclaredFragment(
                id, kind, component, expected, read, write, effect,
                ReadStringArray(fragment, "inports"), ReadStringArray(fragment, "outports")));
        }
        return result;
    }

    /// <summary>manifest 中的一条 <c>[Flow]</c> 步骤（步骤键 → 可执行体 + 端口）。</summary>
    /// <param name="FlowId">流号。</param>
    /// <param name="Key">步骤键。</param>
    /// <param name="Fn">可执行体函数名。</param>
    /// <param name="Inports">入端口键。</param>
    /// <param name="Outports">出端口键。</param>
    public sealed record DeclaredFlowStep(
        string FlowId, string Key, string Fn, IReadOnlyList<string> Inports, IReadOnlyList<string> Outports);

    /// <summary>
    /// 取全部 <c>[Flow]</c> 步骤（G3：启动期函数引用校验改读产物，替代逐文件 <c>Compile</c>）。
    /// <para>未装载 / 非法 ⇒ 空表（调用方回退旧路，不自持策略）。</para>
    /// </summary>
    public IReadOnlyList<DeclaredFlowStep> FlowSteps()
    {
        using var doc = ParseManifest();
        if (doc is null) return Array.Empty<DeclaredFlowStep>();
        if (!doc.RootElement.TryGetProperty("flows", out var flows) || flows.ValueKind != JsonValueKind.Array)
            return Array.Empty<DeclaredFlowStep>();

        var result = new List<DeclaredFlowStep>();
        foreach (var flow in flows.EnumerateArray())
        {
            var flowId = flow.TryGetProperty("flowId", out var fid) ? fid.GetString() ?? string.Empty : string.Empty;
            if (!flow.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array) continue;

            foreach (var step in steps.EnumerateArray())
            {
                var key = step.TryGetProperty("key", out var k) ? k.GetString() ?? string.Empty : string.Empty;
                var fn = step.TryGetProperty("fn", out var f) ? f.GetString() ?? string.Empty : string.Empty;
                result.Add(new DeclaredFlowStep(flowId, key, fn, ReadStringArray(step, "inports"), ReadStringArray(step, "outports")));
            }
        }
        return result;
    }

    /// <summary>manifest 中的一条状态机迁移（<c>from/event → to</c>；可选 step/guard）。</summary>
    public sealed record DeclaredMachineTransition(
        string From, string Event, string To, string? Step, string? Guard, int Priority, bool Internal);

    /// <summary>manifest 中的一条状态机声明（类型级；无实例字段）。</summary>
    public sealed record DeclaredMachine(
        string Id, int Version, string Initial, IReadOnlyList<string> Terminal, string? Over,
        IReadOnlyList<string> States, IReadOnlyList<DeclaredMachineTransition> Transitions);

    /// <summary>
    /// 取全部 <c>[Machine]</c> 声明（类型级状态机定义）。
    /// <para>未装载 / 非法 / 无该段 ⇒ 空表（调用方按既定门控回退，不自持策略）。</para>
    /// </summary>
    public IReadOnlyList<DeclaredMachine> Machines()
    {
        using var doc = ParseManifest();
        if (doc is null) return Array.Empty<DeclaredMachine>();
        if (!doc.RootElement.TryGetProperty("machines", out var machines) || machines.ValueKind != JsonValueKind.Array)
            return Array.Empty<DeclaredMachine>();

        var result = new List<DeclaredMachine>();
        foreach (var machine in machines.EnumerateArray())
        {
            var id = machine.TryGetProperty("id", out var idValue) ? idValue.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;

            var version = machine.TryGetProperty("version", out var versionValue) && versionValue.TryGetInt32(out var v) ? v : 0;
            var initial = machine.TryGetProperty("initial", out var initialValue) ? initialValue.GetString() ?? string.Empty : string.Empty;
            var over = machine.TryGetProperty("over", out var overValue) ? overValue.GetString() : null;

            var transitions = new List<DeclaredMachineTransition>();
            if (machine.TryGetProperty("transitions", out var rows) && rows.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in rows.EnumerateArray())
                {
                    var from = row.TryGetProperty("from", out var f) ? f.GetString() ?? string.Empty : string.Empty;
                    var evt = row.TryGetProperty("event", out var e) ? e.GetString() ?? string.Empty : string.Empty;
                    var to = row.TryGetProperty("to", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                    if (from.Length == 0 || evt.Length == 0 || to.Length == 0) continue;

                    var step = row.TryGetProperty("step", out var s) ? s.GetString() : null;
                    var guard = row.TryGetProperty("guard", out var g) ? g.GetString() : null;
                    var priority = row.TryGetProperty("priority", out var p) && p.TryGetInt32(out var pr) ? pr : 0;
                    var @internal = row.TryGetProperty("internal", out var i) && i.ValueKind == JsonValueKind.True;
                    transitions.Add(new DeclaredMachineTransition(from, evt, to, step, guard, priority, @internal));
                }
            }

            result.Add(new DeclaredMachine(
                id, version, initial, ReadStringArray(machine, "terminal"), over,
                ReadStringArray(machine, "states"), transitions));
        }
        return result;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            var v = item.GetString();
            if (!string.IsNullOrWhiteSpace(v)) list.Add(v!);
        }
        return list;
    }

    private static string ExtractFingerprint(string manifestJson)
    {
        if (string.IsNullOrWhiteSpace(manifestJson)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(manifestJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("fingerprint", out var fp)
                   && fp.ValueKind == JsonValueKind.String
                ? fp.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException) { return string.Empty; }
    }

    private static bool ValidateResources(
        string? manifest, string? roundSpec, string? referenceSchema, List<string> errors)
    {
        ValidateRequiredJson(manifest, DeclaredBundleBuilder.ManifestFileName, errors);
        ValidateRequiredJson(roundSpec, DeclaredBundleBuilder.RoundSpecFileName, errors);
        ValidateRequiredJson(referenceSchema, DeclaredBundleBuilder.ReferenceSchemaFileName, errors);
        ValidateManifest(manifest, errors);

        return errors.Count == 0
               && !string.IsNullOrWhiteSpace(manifest)
               && !string.IsNullOrWhiteSpace(roundSpec)
               && !string.IsNullOrWhiteSpace(referenceSchema);
    }

    private static void ValidateManifest(string? manifest, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(manifest)) return;
        try
        {
            using var doc = JsonDocument.Parse(manifest);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"manifest 根必须是对象，实际为 {root.ValueKind}。");
                return;
            }

            if (!root.TryGetProperty("schema", out var schema)
                || schema.ValueKind != JsonValueKind.String
                || !string.Equals(schema.GetString(), DeclaredBundleBuilder.ManifestSchema, StringComparison.Ordinal))
            {
                errors.Add($"manifest schema 缺失或不是字符串 '{DeclaredBundleBuilder.ManifestSchema}'。");
            }

            if (!root.TryGetProperty("fingerprint", out var fingerprint)
                || fingerprint.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(fingerprint.GetString()))
            {
                errors.Add("manifest fingerprint 缺失、不是字符串或为空。");
            }

            if (!root.TryGetProperty("flows", out var flows) || flows.ValueKind != JsonValueKind.Array)
                errors.Add("manifest flows 缺失或不是数组。");
        }
        catch (JsonException)
        {
            // 已由 JSON 校验记录具体错误。
        }
    }

    private static void ValidateRequiredJson(string? json, string resource, List<string> errors)
    {
        if (json is null)
        {
            errors.Add($"关键资源缺失：{resource}。");
            return;
        }

        ValidateOptionalJson(json, resource, errors);
    }

    private static void ValidateOptionalJson(string? json, string resource, List<string> errors)
    {
        if (json is null) return;
        if (string.IsNullOrWhiteSpace(json))
        {
            errors.Add($"资源为空：{resource}。");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                errors.Add($"资源根不是对象：{resource}（实际 {doc.RootElement.ValueKind}）。");
        }
        catch (JsonException ex)
        {
            errors.Add($"资源 JSON 损坏：{resource}：{ex.Message}");
        }
    }

    private static string? ReadResource(Assembly assembly, string resourceName, List<string> errors)
    {
        try
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            // 缺件是否为错误由调用方按必需/可选语义判定（嵌入模式仅 manifest 必需）。
            if (stream is null) return null;

            // 嵌入资源原样存储：manifest 以 gzip 落库（见 DeclaredBundleBuilder.ManifestCompressedFileName），
            // 兼容旧明文资源（按魔数判定，不依赖资源名后缀）。
            using var gzip = IsGzip(stream) ? new GZipStream(stream, CompressionMode.Decompress) : null;
            using var reader = new StreamReader(gzip ?? stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            errors.Add($"读取嵌入资源失败：{resourceName}：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static bool IsGzip(Stream stream)
    {
        if (!stream.CanSeek) return false;

        var position = stream.Position;
        Span<byte> header = stackalloc byte[2];
        var read = stream.Read(header);
        stream.Position = position;
        return read == 2 && header[0] == 0x1F && header[1] == 0x8B;
    }

    private static string? ReadFileIfExists(string path, List<string> errors)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            errors.Add($"读取产物失败：{Path.GetFileName(path)}：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
