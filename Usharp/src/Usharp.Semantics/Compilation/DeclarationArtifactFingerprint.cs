using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// 声明源指纹的**单一实现**（生成器 / 运行期 / 门禁共用；禁各消费方私拷 SHA256 拼接逻辑）。
/// <para>
/// 口径：按路径序 → <c>{相对路径}|{Lib}|{文本}\n</c> 拼接后取 SHA256（十六进制小写）。
/// <c>root</c> 为空 ⇒ 只取文件名（内存文档/测试口径）。
/// </para>
/// </summary>
public static class DeclarationArtifactFingerprint
{
    /// <summary>全量声明语料指纹。</summary>
    /// <param name="sources">源集。</param>
    /// <param name="root">路径归一基（null/空 = 仅文件名）。</param>
    public static string Of(IEnumerable<UsharpSourceFile> sources, string? root = null)
        => Of(sources, root, preserveFullPathsWhenRootAbsent: false);

    /// <summary>统一指纹实现；<paramref name="preserveFullPathsWhenRootAbsent"/> 仅用于兼容 FromSources 的原始路径口径。</summary>
    public static string Of(
        IEnumerable<UsharpSourceFile> sources, string? root, bool preserveFullPathsWhenRootAbsent)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var buffer = new StringBuilder();
        foreach (var source in sources
                     .OrderBy(s => s.Path, StringComparer.Ordinal)
                     .ThenBy(s => s.Lib ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(s => s.Text ?? string.Empty, StringComparer.Ordinal))
        {
            var path = preserveFullPathsWhenRootAbsent && string.IsNullOrWhiteSpace(root)
                ? (source.Path ?? string.Empty).Replace('\\', '/')
                : NormalizePath(source.Path, root);
            buffer.Append(path).Append('|')
                  .Append(source.Lib ?? string.Empty).Append('|')
                  .Append(source.Text ?? string.Empty).Append('\n');
        }

        return Hash(buffer.ToString());
    }

    /// <summary>
    /// 键空间语料指纹：优先选择文本中实际含 <c>[KeySpace]</c> 声明的源文件；
    /// 也可由调用方传入布局中的 keyspace 角色目录或已归属来源路径，避免按目录名猜测。
    /// 指纹仍沿用既有产物口径：只取文件名、不含 Lib。无该段 ⇒ null。
    /// </summary>
    /// <param name="sources">闭包源集。</param>
    public static string? OfKeyspaces(IEnumerable<UsharpSourceFile> sources)
        => OfKeyspaces(sources, keyspaceSourcePaths: null);

    /// <inheritdoc cref="OfKeyspaces(IEnumerable{UsharpSourceFile})"/>
    /// <param name="sources">闭包源集。</param>
    /// <param name="keyspaceSourcePaths">
    /// 可选的键空间来源路径集合（通常来自 layout 的 keyspaces 角色；支持完整路径、根相对路径、文件名或角色目录）。
    /// 为 null 时按 <c>[KeySpace]</c> 前缀识别；显式传入空集合时只按声明识别。
    /// </param>
    public static string? OfKeyspaces(
        IEnumerable<UsharpSourceFile> sources,
        IEnumerable<string>? keyspaceSourcePaths)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var materialized = sources.ToArray();
        var explicitPaths = keyspaceSourcePaths?
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => NormalizeComparisonPath(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var buffer = new StringBuilder();
        foreach (var source in materialized
                     .Where(s => IsKeyspaceSource(s, explicitPaths))
                     .OrderBy(s => s.Path, StringComparer.Ordinal))
        {
            buffer.Append(Path.GetFileName(source.Path)).Append('|')
                  .Append(source.Text ?? string.Empty).Append('\n');
        }

        return buffer.Length == 0 ? null : Hash(buffer.ToString());
    }

    private static bool IsKeyspaceSource(UsharpSourceFile source, HashSet<string>? explicitPaths)
    {
        if (explicitPaths is { Count: > 0 } && PathMatches(source.Path, explicitPaths)) return true;
        return HasKeySpaceDeclaration(source.Text);
    }

    private static bool HasKeySpaceDeclaration(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        // 只看每个物理行的首个非空白标记，避免字符串/注释中的 "[KeySpace]" 误归属。
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.AsSpan().TrimStart();
            if (trimmed.StartsWith(UsharpLanguage.KeySpacePrefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool PathMatches(string sourcePath, HashSet<string> explicitPaths)
    {
        var full = NormalizeComparisonPath(sourcePath);
        var fileName = NormalizeComparisonPath(Path.GetFileName(sourcePath));
        return explicitPaths.Contains(full)
               || explicitPaths.Contains(fileName)
               || explicitPaths.Any(p =>
                   full.Equals(p, StringComparison.OrdinalIgnoreCase)
                   || full.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)
                   || full.Contains("/" + p + "/", StringComparison.OrdinalIgnoreCase)
                   || full.EndsWith("/" + p, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeComparisonPath(string path)
        => (path ?? string.Empty).Replace('\\', '/').Trim('/');

    /// <summary>路径归一（<c>\</c> → <c>/</c>；root 非空 ⇒ 相对路径）。</summary>
    public static string NormalizePath(string path, string? root)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;

        var normalized = string.IsNullOrWhiteSpace(root)
            ? Path.GetFileName(path)
            : Path.GetRelativePath(root!, path);
        return normalized.Replace('\\', '/');
    }

    private static string Hash(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

}
