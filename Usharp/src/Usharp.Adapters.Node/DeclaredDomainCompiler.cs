using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Modules.Compute.Formula;
using Share.ContextGeometry;
using Usharp.Emit;
using Usharp.Semantics;

namespace Usharp.Adapters.Node;

/// <summary>单域声明编译形态：单文件（无键空间上下文）/ 单文件 + 整包键空间上下文。</summary>
public enum DomainCompileProfile
{
    /// <summary>仅编译该域声明文件（跨层判据缺席 ⇒ 只可见化）。</summary>
    SingleFile,

    /// <summary>该域声明 + 整包 <c>[KeySpace]</c> 上下文（跨层坐标绑定参与判红）。</summary>
    SingleFileWithKeyspace,
}

/// <summary>单域编译结果（<see cref="Json"/> 为空 ⇒ 编译失败或未声明该域，原因见 <see cref="Reason"/>）。</summary>
public sealed record DomainCompileOutcome(
    string? Json,
    IReadOnlyList<UsharpDiagnostic> Diagnostics,
    bool CacheHit,
    string Reason);

/// <summary>
/// 单域声明编译**唯一入口**：内容哈希缓存 + 键空间上下文按目录整体装载。
/// <para>
/// 纪律：① 编译期零写库；② 同内容同形态只编译一次（域装配与位置对账共用同一份结果）；
/// ③ 上下文 = <c>keyspaces</c> 目录全部 <c>.ushar</c>（单文件只带主键空间会因 <c>[KeyLexicon]</c> 缺声明而假红）。
/// </para>
/// </summary>
public static class DeclaredDomainCompiler
{
    // 有界缓存单源 = Modules.Compute.Formula.BoundedCache（容量软上限 + FIFO；禁本工程私建静态字典）。
    private static readonly BoundedCache<string, DomainCompileOutcome> Cache = new(128);
    private static readonly BoundedCache<string, (string Fingerprint, IReadOnlyList<(string Path, string Text)> Docs)> ContextCache = new(64);

    /// <summary>编译单个域声明；命中缓存时 <see cref="DomainCompileOutcome.CacheHit"/> = true。</summary>
    /// <param name="domainPath">域声明文件绝对路径。</param>
    /// <param name="domainKey">期望域键（与 <c>[Domain]</c> 的 id 一致）。</param>
    /// <param name="profile">编译形态。</param>
    /// <param name="keyspaceDirectory">键空间目录（<see cref="DomainCompileProfile.SingleFileWithKeyspace"/> 必填）。</param>
    public static DomainCompileOutcome CompileDomain(
        string domainPath,
        string domainKey,
        DomainCompileProfile profile,
        string? keyspaceDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domainPath);
        var normalizedDomainPath = Path.GetFullPath(domainPath);
        var normalizedKeyspaceDirectory = profile == DomainCompileProfile.SingleFileWithKeyspace
                                          && !string.IsNullOrWhiteSpace(keyspaceDirectory)
            ? Path.GetFullPath(keyspaceDirectory!)
            : null;

        var context = normalizedKeyspaceDirectory is not null
            ? LoadKeyspaceContext(normalizedKeyspaceDirectory)
            : Array.Empty<(string Path, string Text)>();

        var text = File.ReadAllText(normalizedDomainPath);
        var cacheRoot = normalizedKeyspaceDirectory ?? Path.GetDirectoryName(normalizedDomainPath)!;
        var key = Key(normalizedDomainPath, text, domainKey, profile, normalizedKeyspaceDirectory, context);

        if (Cache.TryGet(key, out var hit) && hit is not null)
        {
            return hit with { CacheHit = true };
        }

        var documents = new List<(string Path, string Text)>(context.Count + 1);
        documents.AddRange(context);
        documents.Add((normalizedDomainPath, text));

        var sources = documents
            .Select(static d => new UsharpSourceFile(d.Path, d.Text))
            .ToArray();
        var compilation = UsharpCompilationHost.Shared.Resolve(
            DeclarationClosures.FromSources(sources, identity: "domain:" + normalizedDomainPath, root: cacheRoot));
        if (compilation.HasErrors)
        {
            return Store(key, new DomainCompileOutcome(null, compilation.Diagnostics, false, "compile-errors"));
        }

        var domain = compilation.Domains
            .FirstOrDefault(d => string.Equals(d.DomainId, domainKey, StringComparison.Ordinal));
        if (domain is null)
        {
            return Store(key, new DomainCompileOutcome(null, compilation.Diagnostics, false, "domain-undeclared"));
        }

        var emitted = UsharpNodeSpecEmitter.Emit(compilation, domain.DomainId);
        var diagnostics = compilation.Diagnostics
            .Concat(emitted.Diagnostics)
            .ToArray();
        if (emitted.Json is null || emitted.HasErrors)
        {
            return Store(key, new DomainCompileOutcome(null, diagnostics, false, "emit-errors"));
        }

        return Store(key, new DomainCompileOutcome(emitted.Json, diagnostics, false, "ok"));
    }

    /// <summary>清空缓存（声明重载经 <c>DeclarationReloadRegistry</c> 单点调用）。</summary>
    public static void Reset()
    {
        Cache.Clear();
        ContextCache.Clear();
    }

    private static DomainCompileOutcome Store(string key, DomainCompileOutcome outcome)
    {
        Cache.Set(key, outcome);
        return outcome;
    }

    private static IReadOnlyList<(string Path, string Text)> LoadKeyspaceContext(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return Array.Empty<(string, string)>();
        }

        // 长驻宿主：目录内容（文件集/长度/最后写时间）变化即失效，禁以目录键永久命中旧上下文。
        var fingerprint = Fingerprint(directory);
        if (ContextCache.TryGet(directory, out var cached)
            && string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return cached.Docs;
        }

        // 装载样板收敛到 UsharpSourceLoader（族内唯一实现）。
        // **递归口径**：keyspaces 是分层目录（agent/ contract/ toolface/），只取顶层会把 42KB 主键空间
        // 挡在门外 —— 域文件因跨层坐标未解析而整体 compile-errors（13 个节点域同形失败的根因）。
        var docs = UsharpSourceLoader.FromDirectories(new[] { directory }, search: SearchOption.AllDirectories)
            .Select(static source => (Path: source.Path, Text: source.Text))
            .ToArray();

        ContextCache.Set(directory, (fingerprint, docs));

        return docs;
    }

    private static string Fingerprint(string directory)
    {
        var builder = new StringBuilder();
        // 指纹必须与装载口径同形（递归）：只按顶层算指纹时，改 agent/ 下的键空间不会让上下文失效。
        foreach (var path in Directory.EnumerateFiles(directory, "*.ushar", SearchOption.AllDirectories)
                     .OrderBy(static path => path, StringComparer.Ordinal))
        {
            var info = new FileInfo(path);
            // 递归后同名文件会跨目录重名：指纹取相对路径，不取文件名。
            builder.Append(Path.GetRelativePath(directory, path)).Append('|')
                .Append(info.Length).Append('|')
                .Append(info.LastWriteTimeUtc.Ticks).Append('\n');
        }

        return ContentHash.Sha256Hex(builder.ToString());
    }

    private static string Key(
        string domainPath,
        string domainText,
        string domainKey,
        DomainCompileProfile profile,
        string? keyspaceDirectory,
        IReadOnlyList<(string Path, string Text)> context)
    {
        var builder = new StringBuilder();
        AppendKeyPart(builder, "domain-path", domainPath);
        AppendKeyPart(builder, "domain-key", domainKey);
        AppendKeyPart(builder, "profile", profile.ToString());
        AppendKeyPart(builder, "keyspace-root", keyspaceDirectory ?? string.Empty);
        foreach (var doc in context)
        {
            AppendKeyPart(builder, "context-path", Path.GetFullPath(doc.Path));
            AppendKeyPart(builder, "context-text", doc.Text);
        }

        AppendKeyPart(builder, "domain-text", domainText);
        return ContentHash.Sha256Hex(builder.ToString());
    }

    private static void AppendKeyPart(StringBuilder builder, string name, string value)
    {
        builder.Append(name).Append(':').Append(value.Length).Append(':').Append(value).Append('\n');
    }
}
