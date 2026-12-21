using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plate.DslMethod.Parsing;
using Plate.DslMethod.Schema;
using Plate.ComputeCore;
using Usharp.Adapters.UniversalReference;
using Usharp.Compute;
using Usharp.Emit;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// 冻结声明产物（DeclaredBundle）的**构建结果**：manifest / round-spec / reference-schema 三份 JSON
/// 文本（manifest 另出 gzip 嵌入副本）+ 源指纹 + 编译错误计数。纯数据，不承载读取/写入策略。
/// </summary>
/// <param name="ManifestJson">顶层清单 JSON（flows/nodes/functions/ports/fingerprint）。</param>
/// <param name="RoundSpecJson">逐 <c>[Flow]</c> 的骨架链 JSON（flowId → chain）。</param>
/// <param name="ReferenceSchemaJson">引用词表 Schema JSON（与 <c>reference-schema.generated.json</c> 同形）。</param>
/// <param name="SourceFingerprint">源指纹（全部声明文档内容 SHA256；用于新鲜度对账）。</param>
/// <param name="Errors">编译 error 数（闸A 判据；&gt;0 ⇒ 产物不可信）。</param>
/// <param name="Files">参与本次编译的声明文件（路径序）。</param>
/// <param name="Diagnostics">编译诊断（含键空间发射诊断）。</param>
/// <param name="ComputeManifestJson">计算清单 JSON（仅当闭包含 <c>[Compute]</c> 时非空；纯声明闭包为 null）。</param>
public sealed record DeclaredBundleArtifacts(
    string ManifestJson,
    string RoundSpecJson,
    string ReferenceSchemaJson,
    string KeySpaceJson,
    string CommandsJson,
    string SourceFingerprint,
    int Errors,
    IReadOnlyList<string> Files,
    IReadOnlyList<UsharpDiagnostic> Diagnostics,
    string? ComputeManifestJson = null);

/// <summary>
/// <b>声明单点编译器</b>（G1）：对声明面（<c>Config\nodes\*.ushar</c> + <c>Config\workflows\*.ushar</c>）执行
/// <b>唯一一次</b> <see cref="UsharpCompilation.Compile"/>，产出冻结产物（manifest / round-spec / reference-schema）。
/// <para>
/// 收敛目标（方案 §4.1）：消除「同一份 <c>.ushar</c> 被 ≥5 条路径各自编译」与「失败姿态五路分叉」——
/// 编译只在此处发生一次，其余消费方一律读产物（见 <see cref="DeclaredBundle"/>）。
/// </para>
/// <para>本类零领域逻辑：只把既有发射器（<see cref="UsharpRoundSpecEmitter"/> / <see cref="UsharpReferenceSchemaEmitter"/>）
/// 的产物汇聚为一份快照，不重建解析/校验。</para>
/// </summary>
public static class DeclaredBundleBuilder
{
    /// <summary>节点声明子目录名。</summary>
    public const string NodesDirName = "nodes";

    /// <summary>工作流声明子目录名。</summary>
    public const string WorkflowsDirName = "workflows";

    /// <summary>键空间声明子目录名（<c>[KeySpace]</c>）。</summary>
    public const string KeyspacesDirName = "keyspaces";

    /// <summary>连接点命令声明子目录名（<c>[Command]</c>）。</summary>
    public const string CommandsDirName = "commands";

    /// <summary>状态/矩阵声明子目录名（<c>[Space]</c> / <c>[Matrix]</c>；O2 迁出 commands）。</summary>
    public const string StateDirName = "state";

    /// <summary>提示词段声明文件名（配置根下；<c>[Segment]</c>）。</summary>
    public const string SegmentsFileName = "prompt-segments.ushar";

    /// <summary>键空间产物文件名（与 Agent 侧 keyspace loader 同 schema）。</summary>
    public const string KeySpaceFileName = "agent.keyspace.generated.json";

    /// <summary>生成器版本标记（写入产物，供运行期/门禁自证「产物=生成器当前输出」）。</summary>
    public const string GeneratorVersion = "usharp-emitter/1";

    /// <summary>连接点命令目录产物文件名（<c>ui-commands-v2</c>，<c>readModels</c> 段随读模型声明落地）。</summary>
    public const string CommandsFileName = "ui-commands.generated.json";

    /// <summary>UI 声明产物文件名（<c>ui-declaration-v1</c>；<c>Config/ui</c> 专用闭包产出）。</summary>
    public const string UiDeclarationFileName = "ui-declaration.generated.json";

    /// <summary>产物文件名（磁盘形态）。</summary>
    public const string ManifestFileName = "declared-manifest.json";

    /// <summary>round-spec 产物文件名。</summary>
    public const string RoundSpecFileName = "round-spec.generated.json";

    /// <summary>reference-schema 产物文件名。</summary>
    public const string ReferenceSchemaFileName = "reference-schema.generated.json";

    /// <summary>manifest 嵌入副本文件名（gzip；嵌入资源原样存储，故压缩后再进程序集）。</summary>
    public const string ManifestCompressedFileName = "declared-manifest.json.gz";

    /// <summary>manifest 顶层 schema 标识（哨兵，防手改/漂移）。</summary>
    public const string ManifestSchema = "declared-manifest-v1";

    // 机器产物：不缩进、省略 null、中文不转 \uXXXX（体积优先；门禁按 JSON 结构比对，不依赖缩进）。
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions ReferenceSchemaOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>关系声明目录名（<c>[Relation]</c>/<c>[Invariant]</c>/<c>[Derive]</c> 的唯一声明面）。</summary>
    public const string RelationsDirName = "relations";

    /// <summary>从配置根构建（<c>Config</c> 闭包；目录缺失即空集，不兜底内容）。</summary>
    /// <param name="configRoot">配置根目录（含 <c>nodes</c> / <c>workflows</c> / <c>keyspaces</c> / <c>commands</c> / <c>state</c> / <c>relations</c>）。</param>
    public static DeclaredBundleArtifacts Build(string configRoot)
        => Build(configRoot, DeclarationLayout.FromRoot(configRoot), null, null);

    /// <summary>从配置根构建并注入领域包（闭包含 <c>prompt</c>/<c>llm</c> 角色时必须由调用方注入 Agent 适配包；
    /// 框架层不引用领域适配层，故包集经由本形参传入）。</summary>
    public static DeclaredBundleArtifacts Build(string configRoot, IReadOnlyList<IUsharpDomainPack>? packs)
        => Build(configRoot, DeclarationLayout.FromRoot(configRoot), packs, null);

    /// <summary>从配置根 + 显式布局构建（数据驱动角色范围；模块化目录不改代码）。</summary>
    /// <param name="configRoot">配置根目录。</param>
    /// <param name="layout">声明面布局（闭包组成/命名策略）。</param>
    /// <param name="packs">领域包集（null ⇒ 仅默认语言包；含 <c>[Skill]/[LLMDecl]</c> 的闭包须注入）。</param>
    /// <param name="promptSectionFactory">prompt 段工厂（领域侧序列化 facet；框架层零领域类型依赖）。
    /// 入参 = 本次唯一编译 + prompt 子闭包指纹；返回 null ⇒ 不写 prompt 段。</param>
    public static DeclaredBundleArtifacts Build(
        string configRoot, DeclarationLayout layout, IReadOnlyList<IUsharpDomainPack>? packs = null,
        Func<UsharpCompilation, string, string?>? promptSectionFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        ArgumentNullException.ThrowIfNull(layout);
        var closure = DeclarationClosures.Resolve(layout.Spec("core", configRoot));
        return BuildCore(closure, configRoot, packs, promptSectionFactory);
    }

    /// <summary>装载配置根下声明文档（闭包单一实现：<see cref="DeclarationClosures"/>；本方法仅保留兼容签名）。</summary>
    /// <param name="configRoot">配置根目录。</param>
    public static IReadOnlyList<(string Path, string Text)> LoadConfigDocuments(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        return DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("core", configRoot))
            .Sources.Select(s => (s.Path, s.Text))
            .ToList();
    }

    /// <summary>由给定声明文档构建（<b>唯一一次</b>编译；调用方负责文档集，编译序 = 传入序）。</summary>
    /// <param name="documents">声明文档（路径 + 文本）。</param>
    /// <param name="packs">领域包集（null ⇒ 仅默认语言包）。</param>
    public static DeclaredBundleArtifacts Build(
        IReadOnlyList<(string Path, string Text)> documents, IReadOnlyList<IUsharpDomainPack>? packs = null)
        => BuildCore(DeclarationClosures.FromDocuments(documents), null, packs, null);

    /// <summary>独立计算清单编译使用的包集（始终含计算语法；与主构建的按需补包分开）。</summary>
    private static readonly IReadOnlyList<IUsharpDomainPack> ComputePacks =
        new IUsharpDomainPack[] { UsharpDomainPack.Instance, UsharpComputePack.Instance };

    private const string CorePackId = "usharp";
    private const string ComputePackId = "usharp.compute";

    /// <summary>
    /// 包按 Id 去重，用户包保持原序并优先；计算闭包只补缺失的核心包/计算包。
    /// 同一 Id 的用户定制核心包不会被框架默认实例追加到后面（避免规则、前缀重复执行）。
    /// </summary>
    private static IReadOnlyList<IUsharpDomainPack>? ResolvePacks(
        IReadOnlyList<IUsharpDomainPack>? packs, bool hasCompute)
    {
        if (packs is null && !hasCompute) return null;

        var resolved = new List<IUsharpDomainPack>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (packs is not null)
        {
            foreach (var pack in ExpandPacks(packs))
            {
                if (pack is null || string.IsNullOrWhiteSpace(pack.Id) || !ids.Add(pack.Id)) continue;
                resolved.Add(pack);
            }
        }

        if (hasCompute)
        {
            if (ids.Add(CorePackId)) resolved.Add(UsharpDomainPack.Instance);
            if (ids.Add(ComputePackId)) resolved.Add(UsharpComputePack.Instance);
        }

        return resolved;
    }

    /// <summary>与 <see cref="UsharpPrefixScope"/> 相同的深度优先展开序；去重只移除同 Id 的重复实例。</summary>
    private static IEnumerable<IUsharpDomainPack> ExpandPacks(IEnumerable<IUsharpDomainPack> packs)
    {
        foreach (var pack in packs)
        {
            if (pack is CompositeDomainPack composite)
            {
                foreach (var inner in ExpandPacks(composite.Packs)) yield return inner;
                continue;
            }

            yield return pack;
        }
    }

    private static readonly DslPrefixSet ComputeDetectionScope = UsharpPrefixScope.Resolve(
        new IUsharpDomainPack[] { UsharpComputePack.Instance });

    /// <summary>
    /// 预编译分类：只识别行首真实 Compute 声明；缩进的 Compute 续行也视为需要计算包，
    /// 以便正式编译产生既有 US8002，而不是退回 US0013。解析失败时保留原文保守探测。
    /// </summary>
    private static bool DetectCompute(string? text, string path)
    {
        text ??= string.Empty;
        try
        {
            var document = UsharpParser.Parse(
                text, path, UsharpParser.DefaultLib, ComputeDetectionScope);
            if (UsharpComputeClassifier.HasComputation(document)) return true;
        }
        catch
        {
            return text.Contains(UsharpComputeClassifier.ComputePrefix, StringComparison.Ordinal);
        }

        // 与 ComputeBoundaryScanner 相同的 fence 口径：只探测缩进标记，避免 fenced 示例误开计算包。
        var fence = false;
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                fence = !fence;
                continue;
            }

            if (!fence
                && line.Length != line.TrimStart().Length
                && trimmed.StartsWith(UsharpComputeClassifier.ComputePrefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static UsharpDiagnostic ToUsharpDiagnostic(ComputeDiagnostic diagnostic)
        => UsharpDiagnostic.Error(diagnostic.Code, diagnostic.Message, diagnostic.File, diagnostic.Line);

    private static DeclaredBundleArtifacts BuildCore(
        DeclarationClosure closure, string? configRoot, IReadOnlyList<IUsharpDomainPack>? packs,
        Func<UsharpCompilation, string, string?>? promptSectionFactory)
    {
        ArgumentNullException.ThrowIfNull(closure);

        var hasCompute = closure.Sources.Any(s => DetectCompute(s.Text, s.Path));
        var effectivePacks = ResolvePacks(packs, hasCompute);
        var compilation = effectivePacks is { Count: > 0 }
            ? UsharpCompilationHost.Shared.Resolve(closure, effectivePacks)
            : UsharpCompilationHost.Shared.Resolve(closure);
        var fingerprint = closure.Fingerprint;
        var nodes = UsharpNodePortReader.Read(compilation.Declarations);
        var manifest = BuildManifest(compilation, nodes, fingerprint, closure, promptSectionFactory);
        var roundSpecDiagnostics = new List<UsharpDiagnostic>();
        var roundSpec = BuildRoundSpec(compilation, roundSpecDiagnostics);
        var referenceSchema = SerializeReferenceSchema(UsharpReferenceSchemaEmitter.Emit(compilation));
        var keyspaceRoleDirectories = closure.Spec.Scopes?
            .Where(s => string.Equals(s.Role, "keyspaces", StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Directories)
            .ToArray();
        var keySpace = UsharpKeySpaceEmitter.Emit(
            compilation,
            DeclarationArtifactFingerprint.OfKeyspaces(closure.Sources, keyspaceRoleDirectories),
            GeneratorVersion);
        var commandsJson = UsharpCommandEmitter.Emit(compilation);

        var diagnostics = compilation.Diagnostics.ToList();
        foreach (var diagnostic in keySpace.Diagnostics)
        {
            // 身份闸已在同一第二个 [KeySpace] 上报告重复；发射器保留独立调用时的诊断，
            // 但 Bundle 聚合不能把同一缺陷按两种消息重复计数。
            if (diagnostic.Code == UsharpCodes.KeySpaceDuplicate
                && compilation.Diagnostics.Any(existing =>
                    existing.Code == diagnostic.Code
                    && existing.SourceFile == diagnostic.SourceFile
                    && existing.LineNumber == diagnostic.LineNumber))
                continue;
            if (!diagnostics.Contains(diagnostic)) diagnostics.Add(diagnostic);
        }
        foreach (var diagnostic in roundSpecDiagnostics)
            if (!diagnostics.Contains(diagnostic)) diagnostics.Add(diagnostic);
        var errors = diagnostics.Count(d => d.Severity == UsharpSeverity.Error);

        string? computeManifest = null;
        if (hasCompute)
        {
            var compute = UsharpComputeCompiler.Compile(compilation.Documents);
            foreach (var diagnostic in compute.Diagnostics.Select(ToUsharpDiagnostic))
            {
                if (!diagnostics.Contains(diagnostic)) diagnostics.Add(diagnostic);
            }

            errors = diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
            // 任一编译/计算错误都意味着清单不可信；宁可缺失，也不落半成品。
            if (errors == 0
                && ComputeManifest.TryToCanonicalJson(compilation.Documents, compute, out var json, out _))
                computeManifest = json;
        }

        return new DeclaredBundleArtifacts(
            JsonSerializer.Serialize(manifest, ManifestOptions),
            JsonSerializer.Serialize(roundSpec, ManifestOptions),
            referenceSchema,
            keySpace.Json ?? "null",
            commandsJson,
            fingerprint,
            errors,
            closure.Sources.Select(s => s.Path).ToList(),
            diagnostics,
            computeManifest);
    }

    /// <summary>
    /// 由 <c>Config\ui</c> 专用闭包构建工作台两部分声明（<c>workspace-parts-v1</c>）。
    /// <para>错误 &gt; 0 ⇒ <c>Json = null</c>（不产出半成品；失败姿态由调用方/门禁裁决）。</para>
    /// </summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildWorkspaceParts(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpWorkspacePartEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>
    /// 由 <c>Config\ui</c> 专用闭包构建工作台文本槽声明（<c>workspace-texts-v1</c>）。
    /// <para>错误 &gt; 0 ⇒ <c>Json = null</c>（不产出半成品）。</para>
    /// </summary>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildWorkspaceTexts(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpWorkspaceTextEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>
    /// 由 <c>Config\ui</c> 专用闭包构建数据面声明（<c>data-surfaces-v1</c>）。
    /// </summary>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildDataSurfaces(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpDataSurfaceEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>
    /// 由 <c>Config\ui</c> 专用闭包构建编辑面声明（<c>edit-surface-v1</c>）。
    /// <para>错误 &gt; 0 ⇒ <c>Json = null</c>（不产出半成品；失败姿态由调用方/门禁裁决）。</para>
    /// </summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildEditSurface(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpEditSurfaceEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>写出三份产物到目录（存在即覆盖；产物名 = 各 <c>FileName</c> 常量）。</summary>
    /// <param name="outputDir">输出目录（不存在则创建）。</param>
    /// <param name="artifacts">构建结果。</param>
    public static void WriteTo(string outputDir, DeclaredBundleArtifacts artifacts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);
        ArgumentNullException.ThrowIfNull(artifacts);

        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, ManifestFileName), artifacts.ManifestJson, Encoding.UTF8);
        File.WriteAllText(Path.Combine(outputDir, RoundSpecFileName), artifacts.RoundSpecJson, Encoding.UTF8);
        File.WriteAllText(Path.Combine(outputDir, ReferenceSchemaFileName), artifacts.ReferenceSchemaJson, Encoding.UTF8);
        File.WriteAllText(Path.Combine(outputDir, KeySpaceFileName), artifacts.KeySpaceJson, Encoding.UTF8);
        File.WriteAllText(Path.Combine(outputDir, CommandsFileName), artifacts.CommandsJson, Encoding.UTF8);
        var computePath = Path.Combine(outputDir, ComputeManifest.FileName);
        if (artifacts.ComputeManifestJson is not null)
            File.WriteAllText(computePath, artifacts.ComputeManifestJson, Encoding.UTF8);
        else if (File.Exists(computePath))
            File.Delete(computePath); // 失败/无 Compute 的本轮不得遗留上一轮成功清单。
        WriteGzip(Path.Combine(outputDir, ManifestCompressedFileName), artifacts.ManifestJson);
    }

    /// <summary>
    /// 由配置根构建计算清单（<c>compute.manifest.json</c>）：编译闭包 + 计算分析，返回规范化 JSON 与诊断计数。
    /// <para>纯声明闭包也可调用（产出空 files 列表）；本方法不写盘，落盘由调用方决定（CLI/Bundle/生成器）。</para>
    /// </summary>
    public static (string? Json, int Units, int Errors, IReadOnlyList<ComputeDiagnostic> Diagnostics)
        BuildComputeManifest(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("core", configRoot));
        return BuildComputeManifest(closure);
    }

    private static (string? Json, int Units, int Errors, IReadOnlyList<ComputeDiagnostic> Diagnostics)
        BuildComputeManifest(DeclarationClosure closure)
    {
        ArgumentNullException.ThrowIfNull(closure);
        var compilation = UsharpCompilationHost.Shared.Resolve(closure, ComputePacks);
        var result = UsharpComputeCompiler.Compile(compilation.Documents);
        var diagnostics = compilation.Errors
            .Select(d => new ComputeDiagnostic(d.Code, d.Message, d.SourceFile, d.LineNumber))
            .Concat(result.Diagnostics)
            .GroupBy(d => (d.Code, d.Message, d.File, d.Line))
            .Select(g => g.First())
            .ToArray();
        if (!ComputeManifest.TryToCanonicalJson(compilation.Documents, result, out var json, out _)
            || compilation.HasErrors)
            return (null, result.Units.Count, diagnostics.Length, diagnostics);
        return (json, result.Units.Count, diagnostics.Length, diagnostics);
    }

    /// <summary>源指纹：委托 <see cref="DeclarationArtifactFingerprint"/>（唯一实现）。</summary>
    /// <param name="documents">声明文档。</param>
    public static string Fingerprint(IEnumerable<(string Path, string Text)> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        return DeclarationArtifactFingerprint.Of(
            documents.Select(d => new UsharpSourceFile(d.Path, d.Text ?? string.Empty, null)));
    }

    /// <summary>
    /// 由 <c>Config\ui</c> 专用闭包构建轴声明（<c>ui-axis-v1</c>）：轴项 = (axis, id) + facet 集。
    /// <para>错误 &gt; 0 ⇒ <c>Json = null</c>（不产出；失败姿态由调用方/门禁裁决）。</para>
    /// </summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildUiAxis(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpUiAxisEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>
    /// 由 <c>Config\ui</c> 专用闭包构建 UI 声明产物（不并入主 manifest 词表段）。
    /// <para>错误 &gt; 0 ⇒ <c>Json = null</c>（不产出；失败姿态由调用方/门禁裁决）。</para>
    /// </summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildUiDeclaration(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpUiDeclarationEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>
    /// 由 <c>Config\gather</c> 专用闭包构建聚拢视图声明（gather-spec-v1）。
    /// <para>错误 &gt; 0 ⇒ <c>Json = null</c>（不产出；失败姿态由调用方/门禁裁决）。</para>
    /// </summary>
    /// <param name="configRoot">配置根（含 <c>gather</c> 子目录）。</param>
    public static (string? Json, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildGatherViews(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("gather", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = UsharpGatherViewSpecEmitter.Emit(compilation);
        var diagnostics = compilation.Errors.Concat(emitted.Diagnostics).ToArray();
        var errors = diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        // 闸A（声明面编译）有错 ⇒ 不得产出：否则门禁只打印 errors=N 却落盘半成品。
        return (errors > 0 ? null : emitted.Json, errors, diagnostics);
    }

    /// <summary>
    /// 由 <c>Config\types</c> 专用闭包构建类型目录（agent-types-v1）。
    /// <para>三件套（carrier / validator / values）缺一即不产出；产物入 git，漂移由生成物门禁对账。</para>
    /// </summary>
    /// <param name="configRoot">配置根（含 <c>types</c> 子目录）。</param>
    public static (string? Json, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildTypeCatalog(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("types", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = UsharpTypeCatalogEmitter.Emit(compilation);
        var diagnostics = compilation.Errors.Concat(emitted.Diagnostics).ToArray();
        var errors = diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, errors, diagnostics);
    }

    /// <summary>由 <c>Config\nodes</c> 闭包构建字段词表（field-vocabulary-v1）。</summary>
    /// <param name="configRoot">配置根（含 <c>nodes</c> 子目录）。</param>
    public static (string? Json, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildFieldVocabulary(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("core", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = UsharpFieldVocabularyEmitter.Emit(compilation);
        var diagnostics = compilation.Errors.Concat(emitted.Diagnostics).ToArray();
        var errors = diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, errors, diagnostics);
    }

    /// <summary>由 <c>Config\ui</c> 闭包构建载体映射（surface-map-v1）。</summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    public static (string? Json, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildSurfaceMap(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = UsharpSurfaceMapEmitter.Emit(compilation);
        var diagnostics = compilation.Errors.Concat(emitted.Diagnostics).ToArray();
        var errors = diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, errors, diagnostics);
    }

    /// <summary>由 <c>Config\ui</c> 闭包构建 UI 个性化程序（ui-v1：token/slot/skin/part 单一产物）。</summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildUiProgram(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = Usharp.Emit.UsharpUiProgramEmitter.Emit(compilation);
        var errors = compilation.Errors.Count + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, emitted.Diagnostics);
    }

    /// <summary>由 <c>Config\ui</c> 闭包构建表面程序（surface-v1：容器/映射/视图单一产物）。</summary>
    /// <param name="configRoot">配置根（含 <c>ui</c> 子目录）。</param>
    /// <param name="tokensFile">token/皮肤来源（<c>ui.generated.json</c>；缺失 ⇒ 不做值替换，保持旧行为）。</param>
    /// <param name="sourceRoot">仓库根（provenance 相对路径与运行期复算的基准；null ⇒ 取 <paramref name="configRoot"/> 的父目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        BuildSurfaceProgram(string configRoot, string? tokensFile = null, string? sourceRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("ui", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var tokenTable = SurfaceTokenTableLoader.Load(tokensFile, out var tokenError);
        var provenance = BuildSurfaceProvenance(closure, tokensFile, configRoot, sourceRoot);
        var emitted = Usharp.Emit.UsharpSurfaceProgramEmitter.Emit(compilation, tokenTable, provenance);

        IReadOnlyList<UsharpDiagnostic> diagnostics = emitted.Diagnostics;
        if (tokenError is not null)
        {
            diagnostics = diagnostics
                .Append(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible, tokenError, tokensFile ?? string.Empty, 1))
                .ToArray();
        }

        var errors = compilation.Errors.Count + diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        return (errors > 0 ? null : emitted.Json, emitted.Fingerprint ?? string.Empty, errors, diagnostics);
    }

    /// <summary>
    /// 源输入摘要（provenance）：闭包内全部声明文件 + token 来源，路径相对仓库根（<c>/</c> 分隔）。
    /// <para>运行期按同一份清单复算摘要即可发现「源改了但产物没重生成」。</para>
    /// </summary>
    private static SurfaceProgramProvenance? BuildSurfaceProvenance(
        DeclarationClosure closure, string? tokensFile, string configRoot, string? sourceRoot)
    {
        var root = !string.IsNullOrWhiteSpace(sourceRoot)
            ? Path.GetFullPath(sourceRoot!)
            : Path.GetDirectoryName(Path.GetFullPath(configRoot));
        if (string.IsNullOrWhiteSpace(root)) return null;

        var inputs = new List<(string Path, string Text)>(closure.Sources.Count + 1);
        foreach (var source in closure.Sources)
        {
            inputs.Add((RelativeTo(root!, source.Path), source.Text ?? string.Empty));
        }

        if (!string.IsNullOrWhiteSpace(tokensFile) && File.Exists(tokensFile))
        {
            inputs.Add((RelativeTo(root!, tokensFile!), File.ReadAllText(tokensFile!)));
        }

        return SurfaceProgramProvenance.Build(inputs);
    }

    /// <summary>绝对路径 → 相对仓库根（<c>/</c> 分隔）；越出根 ⇒ 直接失败（产物不可被运行期复算）。</summary>
    private static string RelativeTo(string root, string path)
    {
        var relative = Path.GetRelativePath(root, Path.GetFullPath(path)).Replace('\\', '/');
        if (relative.StartsWith("../", StringComparison.Ordinal) || relative == "..")
        {
            throw new InvalidOperationException($"provenance 源输入越出仓库根：{path}（root={root}）");
        }

        return relative;
    }

    /// <summary>写出 UI 声明产物（UTF-8 无 BOM；目录不存在则创建）。</summary>
    /// <param name="outputFile">产物文件路径。</param>
    /// <param name="json">产物 JSON。</param>
    public static void WriteUiDeclaration(string outputFile, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFile);
        ArgumentNullException.ThrowIfNull(json);
        var directory = Path.GetDirectoryName(outputFile);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(outputFile, json, new UTF8Encoding(false));
    }

    private static void WriteGzip(string path, string content)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: false);
        using var writer = new StreamWriter(gzip, new UTF8Encoding(false));
        writer.Write(content);
    }

    /// <summary>引用词表 Schema → 紧凑 JSON；SourceFile 归一为文件名（去机器相关绝对路径）。</summary>
    private static string SerializeReferenceSchema(ReferenceSchema schema)
    {
        schema.Nodes = schema.Nodes
            .Select(n => n with { SourceFile = Path.GetFileName(n.SourceFile) }).ToList();
        schema.Edges = schema.Edges
            .Select(e => e with { SourceFile = Path.GetFileName(e.SourceFile) }).ToList();
        schema.Constraints = schema.Constraints
            .Select(c => c with { SourceFile = Path.GetFileName(c.SourceFile) }).ToList();

        return JsonSerializer.Serialize(schema, ReferenceSchemaOptions);
    }

    private static ManifestDocument BuildManifest(
        UsharpCompilation compilation, IReadOnlyDictionary<string, UsharpNodeSpec> nodes, string fingerprint,
        DeclarationClosure closure, Func<UsharpCompilation, string, string?>? promptSectionFactory)
    {
        var flows = new List<ManifestFlow>(compilation.Flows.Count);
        foreach (var flow in compilation.Flows)
        {
            if (string.IsNullOrWhiteSpace(flow.FlowId)) continue;

            var steps = new List<ManifestStep>(flow.Steps.Count);
            // 同文件节点表（D3）：步骤解析优先取本流所在文件的 [Node]，与 UsharpRoundSpecEmitter 同源口径。
            var sameFileNodes = UsharpNodePortReader.Read(compilation.Declarations, flow.SourceFile);
            foreach (var step in flow.Steps)
            {
                if (string.IsNullOrWhiteSpace(step.Key)) continue;
                var spec = Usharp.Emit.UsharpNodeLookup.Resolve(step.Key, sameFileNodes, nodes);
                steps.Add(new ManifestStep(
                    step.Key,
                    spec?.FuncName ?? step.Key,
                    spec?.InputPorts ?? Array.Empty<string>(),
                    spec?.OutputPorts ?? Array.Empty<string>(),
                    spec?.Executor));
            }

            flows.Add(new ManifestFlow(
                FileName(flow.SourceFile), flow.FlowId, flow.OverSpaceId, flow.SuccessCriterion, steps));
        }

        // functions = 声明面全部 fn（nodes 目录 + workflow 内联 [Node] fn=）单源：
        // 只取 nodes.Values 会漏掉 flows 内联声明的 fn（capability_* / signal_observe 等），
        // 使 E13「fn 常量 ⇄ manifest.functions」对账产生假红。
        var functions = nodes.Values
            .Select(n => n.FuncName)
            .Concat(flows.SelectMany(f => f.Steps).Select(s => s.Fn))
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        // 绑定清单（R5）：声明 ↔ 实现面的冻结视图（flowId/stepKey/fn/ports/executor + 源指纹）；
        // 域标识由 Agent 侧按声明域注册表绑定，框架层不持有域词。
        var bindings = flows
            .SelectMany(flow => flow.Steps.Select(step => new ManifestBinding(
                flow.FlowId, step.Key, step.Fn, step.Inports, step.Outports, step.Executor)))
            .OrderBy(b => b.FlowId, StringComparer.Ordinal)
            .ThenBy(b => b.StepKey, StringComparer.Ordinal)
            .ToList();

        // nodes 不落盘：steps 已承载 fn/inports/outports（消费方只读 flows.functions.vocabulary/ports）。
        return new ManifestDocument(
            ManifestSchema,
            fingerprint,
            flows,
            functions,
            new ManifestPorts(
                Distinct(nodes.Values.SelectMany(n => n.InputPorts)),
                Distinct(nodes.Values.SelectMany(n => n.OutputPorts))),
            bindings,
            BuildVocabulary(compilation),
            BuildReadModels(compilation),
            BuildConstants(compilation),
            BuildPrompt(compilation, closure, promptSectionFactory),
            BuildMachines(compilation),
            BuildFragments(compilation));
    }

    /// <summary>
    /// 片段声明段（<c>[Fragment]</c> → manifest <c>fragments</c>）：运行期增益归因与期望的唯一读取面
    /// （分量/期望不得由运行期硬编码，ERR-6/INC-5）。
    /// </summary>
    private static IReadOnlyList<ManifestFragment> BuildFragments(UsharpCompilation compilation)
    {
        if (compilation.Fragments.Count == 0) return Array.Empty<ManifestFragment>();

        var fragments = new List<ManifestFragment>(compilation.Fragments.Count);
        foreach (var fragment in compilation.Fragments)
        {
            if (string.IsNullOrWhiteSpace(fragment.FragmentId)) continue;
            fragments.Add(new ManifestFragment(
                fragment.FragmentId,
                fragment.Kind,
                fragment.Component,
                fragment.Expected ?? 0,
                fragment.Read,
                fragment.Write,
                fragment.Effect,
                fragment.InPorts,
                fragment.OutPorts));
        }
        return fragments;
    }

    /// <summary>
    /// 状态机声明段（<c>[Machine]</c> → manifest <c>machines</c>）：类型级定义冻结；
    /// <c>states</c> 取自 <c>over</c> 空间的 state 词元轴（唯一词表源，禁第二份状态清单）。
    /// </summary>
    private static IReadOnlyList<ManifestMachine> BuildMachines(UsharpCompilation compilation)
    {
        if (compilation.Machines.Count == 0) return Array.Empty<ManifestMachine>();

        var machines = new List<ManifestMachine>(compilation.Machines.Count);
        foreach (var machine in compilation.Machines)
        {
            if (string.IsNullOrWhiteSpace(machine.MachineId)) continue;
            // 外部权威机（authority=external）拓扑归实现面；manifest 只收声明面拓扑机。
            if (machine.IsExternal) continue;

            IReadOnlyList<string> states = Array.Empty<string>();
            if (!string.IsNullOrWhiteSpace(machine.OverSpaceId)
                && compilation.Spaces.TryGet(machine.OverSpaceId!, out var space))
            {
                var axis = space.Axes.FirstOrDefault(a => string.Equals(a.Name, "state", StringComparison.Ordinal));
                if (axis is not null) states = axis.Terms;
            }

            machines.Add(new ManifestMachine(
                machine.MachineId,
                machine.Version ?? 0,
                machine.Initial,
                machine.Terminal,
                machine.OverSpaceId,
                states,
                machine.Transitions.Select(t => new ManifestMachineTransition(
                    t.From, t.Event, t.To, t.Step, t.Guard, t.Priority, t.Internal)).ToList()));
        }
        return machines;
    }

    /// <summary>
    /// prompt 段（G3）：由领域侧工厂把一次编译的 <c>[Skill]/[Profile]/[Segment]/[LLMDecl]</c> facet 记录
    /// 序列化为 JSON；本方法只补 prompt 子闭包指纹（仅 <c>prompt/</c> 与 <c>llm/</c> 源）并冻结为结构段。
    /// 工厂缺省 / 返回 null ⇒ 不写段（框架层零领域类型依赖）。
    /// </summary>
    private static JsonElement? BuildPrompt(
        UsharpCompilation compilation, DeclarationClosure closure,
        Func<UsharpCompilation, string, string?>? promptSectionFactory)
    {
        if (promptSectionFactory is null) return null;

        var promptSources = closure.Sources
            .Where(source => IsPromptSource(source.Path, closure.Root))
            .ToArray();
        var promptFingerprint = promptSources.Length == 0
            ? string.Empty
            : DeclarationArtifactFingerprint.Of(promptSources, closure.Root);

        var json = promptSectionFactory(compilation, promptFingerprint);
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var document = JsonDocument.Parse(json!);
        return document.RootElement.Clone();
    }

    /// <summary>prompt 子闭包判定：相对路径首段 ∈ {<c>prompt</c>, <c>llm</c>}（角色目录，不依赖文件名）。</summary>
    private static bool IsPromptSource(string path, string? root)
    {
        var relative = DeclarationArtifactFingerprint.NormalizePath(path, root);
        return relative.StartsWith("prompt/", StringComparison.OrdinalIgnoreCase)
               || relative.StartsWith("llm/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>常量单元（G5）：<c>[Const]</c> 声明 → manifest <c>constants</c> 段（序 = target/valueType 升序）。</summary>
    private static IReadOnlyList<ManifestConstant> BuildConstants(UsharpCompilation compilation)
        => UsharpConstantsEmitter.Emit(compilation)
            .Select(u => new ManifestConstant(
                u.Target, u.Kind, u.Modifier, u.ValueType,
                u.Members.Select(m => new ManifestConstantMember(m.Name, m.Value)).ToList()))
            .ToList();

    /// <summary>词表（G4）：<c>[Space]</c> 声明 → 空间号 + 种类 + 坐标名表（键型/词元型空间即词表真源）。
    /// <para>坐标**保声明序**（位置即语义：消费方按声明序定位词表取值，禁排序）。</para></summary>
    private static IReadOnlyList<ManifestVocabulary> BuildVocabulary(UsharpCompilation compilation)
    {
        var vocabulary = new List<ManifestVocabulary>(compilation.Spaces.SpaceCount);
        foreach (var space in compilation.Spaces.Spaces)
        {
            vocabulary.Add(new ManifestVocabulary(
                space.SpaceId,
                space.Kind.ToString().ToLowerInvariant(),
                space.Axes.Select(a => a.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList()));
        }
        return vocabulary;
    }

    /// <summary>round-spec 紧凑视图：flowId → 步骤表（键/执行体/入出端口/后继），不落 NodeConfig 样板。</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<ManifestRoundStep>> BuildRoundSpec(
        UsharpCompilation compilation, ICollection<UsharpDiagnostic> diagnostics)
    {
        var spec = new Dictionary<string, IReadOnlyList<ManifestRoundStep>>(StringComparer.Ordinal);
        foreach (var flow in compilation.Flows)
        {
            if (string.IsNullOrWhiteSpace(flow.FlowId)) continue;
            var emitted = UsharpRoundSpecEmitter.Emit(compilation, flow.FlowId);
            foreach (var diagnostic in emitted.Diagnostics) diagnostics.Add(diagnostic);
            if (emitted.Spec is null || emitted.HasErrors || emitted.Spec.Steps.Count == 0) continue;

            var steps = new List<ManifestRoundStep>(emitted.Spec.Steps.Count);
            for (var i = 0; i < emitted.Spec.Steps.Count; i++)
            {
                var step = emitted.Spec.Steps[i];
                var next = i + 1 < emitted.Spec.Steps.Count
                    ? emitted.Spec.Steps[i + 1].EffectiveNodeId
                    : null;
                steps.Add(new ManifestRoundStep(
                    step.EffectiveNodeId,
                    step.FuncName,
                    step.ParameterKeys,
                    step.ResultKeys,
                    next,
                    step.ContextSlots.Count == 0 ? null : step.ContextSlots));
            }
            spec[flow.FlowId] = steps;
        }
        return spec;
    }

    /// <summary>读模型声明段（声明序；漂移守卫按此段对账）。</summary>
    private static IReadOnlyList<ManifestReadModel> BuildReadModels(UsharpCompilation compilation)
    {
        compilation.TryGetFacet<IReadOnlyList<UsharpSegmentDecl>>(out var segments);
        var byKey = new Dictionary<string, UsharpSegmentDecl>(StringComparer.Ordinal);
        if (segments is not null)
            foreach (var segment in segments) byKey.TryAdd(segment.Key, segment);

        return compilation.ReadModels
            .Select(m => new ManifestReadModel(
                m.ModelId, m.Sources, m.Version, m.TtlMs, m.Projector, m.Args,
                m.Fields.Count == 0 ? null : BuildFields(m, byKey)))
            .ToList();
    }

    /// <summary>字段表（序 = <c>fields=</c> 列出顺序；<c>from</c> = 段键）。</summary>
    private static IReadOnlyList<ManifestReadModelField> BuildFields(
        UsharpReadModelDecl model, IReadOnlyDictionary<string, UsharpSegmentDecl> byKey)
        => model.Fields
            .Where(byKey.ContainsKey)
            .Select(key =>
            {
                var segment = byKey[key];
                return new ManifestReadModelField(
                    segment.Field, segment.Type, segment.Order,
                    string.Equals(segment.Requirement, "required", StringComparison.OrdinalIgnoreCase),
                    segment.Key);
            })
            .ToList();

    private static IReadOnlyList<string> Distinct(IEnumerable<string> values)
        => values.Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToList();

    private static string FileName(string? path)
        => string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path!);

    // ---- manifest 结构（camelCase 序列化；键名与方案 §4.1 一致）----
    private sealed record ManifestDocument(
        string Schema, string Fingerprint, IReadOnlyList<ManifestFlow> Flows,
        IReadOnlyList<string> Functions, ManifestPorts Ports,
        IReadOnlyList<ManifestBinding> Bindings,
        IReadOnlyList<ManifestVocabulary> Vocabulary,
        IReadOnlyList<ManifestReadModel> ReadModels,
        IReadOnlyList<ManifestConstant> Constants,
        JsonElement? Prompt = null,
        IReadOnlyList<ManifestMachine>? Machines = null,
        IReadOnlyList<ManifestFragment>? Fragments = null);

    /// <summary>片段声明条目（<c>[Fragment]</c> → manifest.fragments；类型级，无实例字段）。</summary>
    private sealed record ManifestFragment(
        string Id, string Kind, string? Component, int Expected, string? Read, string? Write, string? Effect,
        IReadOnlyList<string> Inports, IReadOnlyList<string> Outports);

    /// <summary>状态机声明条目（<c>[Machine]</c> → manifest.machines；类型级，无实例字段）。</summary>
    private sealed record ManifestMachine(
        string Id, int Version, string Initial, IReadOnlyList<string> Terminal, string? Over,
        IReadOnlyList<string> States, IReadOnlyList<ManifestMachineTransition> Transitions);

    /// <summary>状态机迁移条目（<c>from/event → to</c> + 可选 step/guard）。</summary>
    private sealed record ManifestMachineTransition(
        string From, string Event, string To, string? Step, string? Guard, int Priority, bool Internal);

    /// <summary>成员级声明单元（<c>[Const]</c>；生成器按此段回填 <c>partial</c> 成员）。</summary>
    private sealed record ManifestConstant(
        string Target, string Kind, string Modifier, string ValueType,
        IReadOnlyList<ManifestConstantMember> Members);

    /// <summary>常量成员（名 + 值原文；逐字输出，禁改写）。</summary>
    private sealed record ManifestConstantMember(string Name, string Value);

    /// <summary>读模型声明条目（<c>[ReadModel]</c> 语法单元；漂移守卫按此段对账）。</summary>
    private sealed record ManifestReadModel(
        string Model, IReadOnlyList<string> Sources, string Version, int? Ttl,
        string? Projector, IReadOnlyList<string> Args,
        IReadOnlyList<ManifestReadModelField>? Fields);

    /// <summary>读模型字段条目（<c>fields=</c> → 段声明解析结果；<c>From</c> = 段键）。</summary>
    private sealed record ManifestReadModelField(
        string Name, string Type, int Order, bool Required, string From);

    /// <summary>绑定条目（冻结产物）：声明侧标识 + 实现面函数名 + 端口契约（结构事实）。</summary>
    private sealed record ManifestBinding(
        string FlowId, string StepKey, string Fn,
        IReadOnlyList<string> Inports, IReadOnlyList<string> Outports, string? Executor);

    private sealed record ManifestVocabulary(string Space, string Kind, IReadOnlyList<string> Keys);

    private sealed record ManifestFlow(
        string File, string FlowId, string? Over, string? Success, IReadOnlyList<ManifestStep> Steps);

    private sealed record ManifestStep(
        string Key, string Fn, IReadOnlyList<string> Inports, IReadOnlyList<string> Outports, string? Executor = null);

    private sealed record ManifestPorts(IReadOnlyList<string> Inports, IReadOnlyList<string> Outports);

    // ---- round-spec 紧凑结构（flowId → 步骤表；不落 NodeConfig 样板）----
    private sealed record ManifestRoundStep(
        string Key,
        string Fn,
        IReadOnlyList<string> Inports,
        IReadOnlyList<string> Outports,
        string? Next,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<string>? ContextSlots = null);
}
