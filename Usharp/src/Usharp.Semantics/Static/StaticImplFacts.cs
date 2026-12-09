using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Usharp.Semantics;

/// <summary>
/// 实现面事实（P1）：每个函数实现体的**返回键集**，由外部抽取器（Roslyn）产出为
/// <c>functions.facts.json</c>，本类只读不产 —— 事实源与事实消费分离，运行时不引 Roslyn。
/// <para>
/// <b>为什么必须有这一层</b>：声明面只能判「声明 vs 声明」。2026-12-09 那次 <c>entity_purge</c>
/// 失败的本质是「声明 <c>outports=ok,rebuild_allowed,status,reason_code</c>，实现只产 <c>ok/rebuild_allowed</c>」
/// —— 这是声明 vs 实现的矛盾，缺实现面事实就只能等 <c>exec.port-missing</c> 在运行期报。
/// </para>
/// <para>
/// <b>文件契约</b>（<c>functions.facts.json</c>，UTF-8，schema 见 <see cref="SchemaVersion"/>）：
/// <code>
/// { "schemaVersion": 1,
///   "functions": [
///     { "fn": "entity_purge", "method": "EntityPurgeAsync", "file": "…/EntityLifecycleOpsFunctions.cs",
///       "line": 42, "rejection": true,
///       "branches": [ { "id": "b1", "line": 55, "keys": ["ok", "rebuild_allowed"] } ] } ] }
/// </code>
/// <c>rejection</c> = 实现体是否存在「领域拒绝」返回通道（<c>ok=false</c> 类分支）；
/// <c>branches</c> = 每个 return 分支的键集（键 = 产出信封的键名）。
/// </para>
/// </summary>
public sealed class StaticImplFacts
{
    /// <summary>事实文件名（编译目录根 / 源文件同目录）。</summary>
    public const string FileName = "functions.facts.json";

    /// <summary>当前支持的 schema 版本（不匹配 ⇒ 显式报错，不猜）。</summary>
    public const int SchemaVersion = 1;

    private static readonly StaticImplFacts Empty = new(Array.Empty<StaticImplFn>(), "(none)", "(none)");

    private StaticImplFacts(
        IReadOnlyList<StaticImplFn> functions,
        string sourcePath,
        string fingerprint,
        string? sourceRoot = null,
        IReadOnlyList<StaticImplSkip>? skipped = null,
        IReadOnlyList<StaticImplSource>? sources = null)
    {
        Functions = functions;
        SourcePath = sourcePath;
        Fingerprint = fingerprint;
        SourceRoot = sourceRoot;
        Skipped = skipped ?? Array.Empty<StaticImplSkip>();
        Sources = sources ?? Array.Empty<StaticImplSource>();
    }

    /// <summary>全部函数事实（按文件声明序）。</summary>
    public IReadOnlyList<StaticImplFn> Functions { get; }

    /// <summary>抽取盲区（看见描述符但抽不出分支的函数/实现）；旧版事实无 manifest ⇒ 空表。</summary>
    public IReadOnlyList<StaticImplSkip> Skipped { get; }

    /// <summary>抽取时的源文件清单（相对路径 + 内容哈希），用于新鲜度校验；空 = 旧版事实 ⇒ 校验跳过。</summary>
    public IReadOnlyList<StaticImplSource> Sources { get; }

    /// <summary>抽取时的源码根（绝对路径；null = 未知 ⇒ 新鲜度校验跳过）。</summary>
    public string? SourceRoot { get; }

    /// <summary>事实文件路径（诊断归因）。</summary>
    public string SourcePath { get; }

    /// <summary>事实文件内容指纹（缓存键 / 新鲜度判据复用）。</summary>
    public string Fingerprint { get; }

    /// <summary>无事实（未提供文件）：规则按「目标面为空 ⇒ 跳过」处理，不得误判为「实现什么都不产」。</summary>
    public static StaticImplFacts None => Empty;

    /// <summary>
    /// 装载事实文件。<paramref name="path"/> 为 null/空/不存在 ⇒ <see cref="None"/>（非错误）。
    /// 文件存在但不可解析/版本不符/条目缺键 ⇒ 返回 error（调用方须报出，禁静默降级）。
    /// </summary>
    public static StaticImplFacts Load(string? path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return Empty;

        string text;
        try
        {
            text = System.IO.File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            error = $"实现面事实文件不可读：{path}（{ex.Message}）";
            return Empty;
        }

        return Parse(text, path, out error);
    }

    /// <summary>解析事实文本（<paramref name="origin"/> 仅用于错误归因）。</summary>
    public static StaticImplFacts Parse(string text, string origin, out string? error)
    {
        error = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            error = $"{FileName} 不是合法 JSON（{origin}）：{ex.Message}";
            return Empty;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"{FileName} 顶层须为对象（{origin}）";
                return Empty;
            }

            if (!root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number
                || version.GetInt32() != SchemaVersion)
            {
                error = $"{FileName} 的 schemaVersion 须为 {SchemaVersion}（{origin}；不猜旧格式）";
                return Empty;
            }

            if (!root.TryGetProperty("functions", out var functions) || functions.ValueKind != JsonValueKind.Array)
            {
                error = $"{FileName} 缺 functions 数组（{origin}）";
                return Empty;
            }

            var list = new List<StaticImplFn>();
            foreach (var element in functions.EnumerateArray())
            {
                if (!TryReadFunction(element, origin, out var fn, out var why))
                {
                    error = why;
                    return Empty;
                }

                list.Add(fn);
            }

            if (!TryReadManifest(root, origin, out var manifest, out var manifestError))
            {
                error = manifestError;
                return Empty;
            }

            return new StaticImplFacts(
                list, origin, Fnv1a(text), manifest.Root, manifest.Skipped, manifest.Sources);
        }
    }

    private sealed record Manifest(
        string? Root,
        IReadOnlyList<StaticImplSkip> Skipped,
        IReadOnlyList<StaticImplSource> Sources)
    {
        public static readonly Manifest Empty = new(null, Array.Empty<StaticImplSkip>(), Array.Empty<StaticImplSource>());
    }

    /// <summary>
    /// 读 <c>manifest</c>（抽取器自述：源码根、源文件清单、抽调盲区）。
    /// 缺省 ⇒ 空（旧版事实可用，但新鲜度与盲区两项判据无从执行 —— 由调用方按「不可判」处理，不猜测）。
    /// </summary>
    private static bool TryReadManifest(JsonElement root, string origin, out Manifest manifest, out string? error)
    {
        manifest = Manifest.Empty;
        error = null;

        if (!root.TryGetProperty("manifest", out var node) || node.ValueKind == JsonValueKind.Null) return true;
        if (node.ValueKind != JsonValueKind.Object)
        {
            error = $"{FileName} 的 manifest 须为对象（{origin}）";
            return false;
        }

        var sourceRoot = ReadString(node, "root");
        var skipped = new List<StaticImplSkip>();
        if (node.TryGetProperty("skipped", out var skipArray) && skipArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in skipArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = $"{FileName} 的 manifest.skipped 元素须为对象（{origin}）";
                    return false;
                }

                var reason = ReadString(item, "reason");
                if (string.IsNullOrWhiteSpace(reason))
                {
                    error = $"{FileName} 的 manifest.skipped 元素缺 reason（盲区必须带原因，禁空描述）（{origin}）";
                    return false;
                }

                skipped.Add(new StaticImplSkip(
                    ReadString(item, "fn"),
                    ReadString(item, "file") ?? origin,
                    ReadInt(item, "line"),
                    reason.Trim()));
            }
        }

        var sources = new List<StaticImplSource>();
        if (node.TryGetProperty("sources", out var sourceArray) && sourceArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sourceArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = $"{FileName} 的 manifest.sources 元素须为对象（{origin}）";
                    return false;
                }

                var file = ReadString(item, "file");
                var hash = ReadString(item, "hash");
                if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(hash))
                {
                    error = $"{FileName} 的 manifest.sources 元素须带 file 与 hash（{origin}）";
                    return false;
                }

                sources.Add(new StaticImplSource(file.Trim(), hash.Trim()));
            }
        }

        manifest = new Manifest(sourceRoot, skipped, sources);
        return true;
    }

    private static bool TryReadFunction(JsonElement element, string origin, out StaticImplFn fn, out string? error)
    {
        fn = null!;
        error = null;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = $"{FileName} 的 functions 元素须为对象（{origin}）";
            return false;
        }

        var name = ReadString(element, "fn");
        if (string.IsNullOrWhiteSpace(name))
        {
            error = $"{FileName} 的 functions 元素缺 fn（{origin}）";
            return false;
        }

        var method = ReadString(element, "method");
        var file = ReadString(element, "file") ?? origin;
        var line = ReadInt(element, "line");
        var rejection = element.TryGetProperty("rejection", out var r)
                        && r.ValueKind == JsonValueKind.True;

        var branches = new List<StaticImplBranch>();
        if (element.TryGetProperty("branches", out var branchArray) && branchArray.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var branch in branchArray.EnumerateArray())
            {
                index++;
                if (branch.ValueKind != JsonValueKind.Object)
                {
                    error = $"{FileName} 的 fn='{name}' 的 branches 元素须为对象（{origin}）";
                    return false;
                }

                var id = ReadString(branch, "id") ?? $"b{index}";
                var keys = new List<string>();
                if (branch.TryGetProperty("keys", out var keyArray) && keyArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var key in keyArray.EnumerateArray())
                    {
                        if (key.ValueKind != JsonValueKind.String)
                        {
                            error = $"{FileName} 的 fn='{name}' 的 branch='{id}' 的 keys 须为字符串数组（{origin}）";
                            return false;
                        }

                        var value = key.GetString();
                        if (!string.IsNullOrWhiteSpace(value)) keys.Add(value.Trim());
                    }
                }

                branches.Add(new StaticImplBranch(id, ReadInt(branch, "line"), keys));
            }
        }

        if (!TryReadProduced(element, name!, origin, out var produced, out var producedError))
        {
            error = producedError;
            return false;
        }

        if (branches.Count == 0)
        {
            error = $"{FileName} 的 fn='{name}' 没有任何 return 分支（无事实即不得放行：抽不出分支的实现须显式登记为空数组以外形态）";
            return false;
        }

        fn = new StaticImplFn(name.Trim(), method, file, line, rejection, branches, produced);
        return true;
    }

    /// <summary>
    /// 读 <c>produced</c>（描述符第三参 <c>producedPorts</c> 的实参，即**实现自述产出**）。
    /// 缺省 ⇒ 空表（多数描述符只传两参，「未自述」不等于「自述为空」以外的任何事，
    /// 因此该字段缺失时下游规则无来源集合可用 ⇒ 自动跳过，不会误报）。
    /// </summary>
    private static bool TryReadProduced(JsonElement element, string name, string origin, out List<string> produced, out string? error)
    {
        produced = new List<string>();
        error = null;
        if (!element.TryGetProperty("produced", out var array) || array.ValueKind == JsonValueKind.Null) return true;
        if (array.ValueKind != JsonValueKind.Array)
        {
            error = $"{FileName} 的 fn='{name}' 的 produced 须为字符串数组（{origin}）";
            return false;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"{FileName} 的 fn='{name}' 的 produced 项须为字符串（{origin}）";
                return false;
            }

            var value = item.GetString();
            if (!string.IsNullOrWhiteSpace(value)) produced.Add(value.Trim());
        }

        return true;
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int ReadInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt32(out var number)
            ? number
            : 0;

    private static string Fnv1a(string text)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= prime;
        }

        return hash.ToString("x16");
    }
}

/// <summary>一个函数实现面的键事实。</summary>
/// <param name="Fn">函数名（与 <c>[Node] fn=</c> 同一坐标）。</param>
/// <param name="Method">C# 方法名（归因用；可为 null）。</param>
/// <param name="File">实现源文件（归因用）。</param>
/// <param name="Line">函数声明行（归因用；0 = 未知）。</param>
/// <param name="HasRejection">是否存在领域拒绝返回通道。</param>
/// <param name="Branches">全部 return 分支。</param>
/// <param name="Produced">实现自述产出（描述符第三参；null/空 = 未自述）。</param>
public sealed record StaticImplFn(
    string Fn,
    string? Method,
    string File,
    int Line,
    bool HasRejection,
    IReadOnlyList<StaticImplBranch> Branches,
    IReadOnlyList<string>? Produced = null)
{
    /// <summary>实现自述产出（去 null；供「承诺 vs 兑现」判据读取）。</summary>
    public IReadOnlyList<string> ProducedPorts
        => Produced is null || Produced.Count == 0 ? Array.Empty<string>() : Produced;

    /// <summary>实现体产出的全部键（并集，声明序去重）。</summary>
    public IReadOnlyList<string> Keys
        => Branches.SelectMany(b => b.Keys).Distinct(StringComparer.Ordinal).ToList();
}

/// <summary>抽取盲区：抽取器看见描述符但未产出分支事实（该函数的交叉判据全部被跳过）。</summary>
/// <param name="Fn">函数名（可缺：连函数名都没解析出来时）。</param>
/// <param name="File">描述符所在源文件。</param>
/// <param name="Line">描述符行号（0 = 未知）。</param>
/// <param name="Reason">抽调原因（不许为空 —— 盲区必须可解释）。</param>
public sealed record StaticImplSkip(string? Fn, string File, int Line, string Reason);

/// <summary>抽取时的源文件条目（相对源码根、正斜杠、<c>hash = SHA-256(UTF8 文本) 前 16 位小写十六进制</c>）。</summary>
/// <param name="File">相对源码根的路径（正斜杠）。</param>
/// <param name="Hash">内容哈希（算法见类型说明；与抽取器同一口径）。</param>
public sealed record StaticImplSource(string File, string Hash);

/// <summary>一个 return 分支的键集。</summary>
/// <param name="Id">分支标识（抽取器给，缺省 b1..bn）。</param>
/// <param name="Line">返回语句行号（0 = 未知）。</param>
/// <param name="Keys">该分支的产出键。</param>
public sealed record StaticImplBranch(string Id, int Line, IReadOnlyList<string> Keys);
