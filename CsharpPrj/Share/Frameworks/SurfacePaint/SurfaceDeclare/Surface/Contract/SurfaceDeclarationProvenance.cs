#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Plate.JsonMethod.Utilities;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>单条源输入（路径相对仓库根，<c>/</c> 分隔）。</summary>
/// <param name="Path">相对仓库根的路径。</param>
/// <param name="Sha256">文件内容摘要（小写 hex）。</param>
public sealed record SurfaceDeclarationProvenanceSource(string Path, string Sha256);

/// <summary>
/// 产物的**源输入摘要**（新鲜度判据）：产物自哈希只证明「没被手改」，
/// 本结构证明「生成时读到的源」与「现在盘上的源」一致。
/// </summary>
/// <param name="Algorithm">摘要算法（须 = <c>sha256</c>）。</param>
/// <param name="Digest">输入清单聚合摘要。</param>
/// <param name="Sources">源输入清单。</param>
public sealed record SurfaceDeclarationProvenance(
    string Algorithm,
    string Digest,
    IReadOnlyList<SurfaceDeclarationProvenanceSource> Sources)
{
    /// <summary>产物键名。</summary>
    public const string PropertyName = "provenance";

    /// <summary>从产物根读取 provenance（缺失/结构非法 ⇒ null 由调用方按码区分）。</summary>
    /// <param name="root">产物根元素。</param>
    internal static SurfaceDeclarationProvenance? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(PropertyName, out var node)
            || node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var algorithm = Text(node, "algorithm");
        var digest = Text(node, "digest");
        if (algorithm.Length == 0 || digest.Length == 0) return null;

        if (!node.TryGetProperty("sources", out var sourcesNode) || sourcesNode.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var sources = new List<SurfaceDeclarationProvenanceSource>();
        foreach (var item in sourcesNode.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            var path = Text(item, "path");
            var sha = Text(item, "sha256");
            if (path.Length == 0 || sha.Length == 0) return null;
            sources.Add(new SurfaceDeclarationProvenanceSource(path, sha));
        }

        return sources.Count == 0 ? null : new SurfaceDeclarationProvenance(algorithm, digest, sources);
    }

    /// <summary>
    /// 新鲜度校验：逐源文件复算摘要 + 聚合摘要对账。
    /// </summary>
    /// <param name="sourceRoot">源输入根（仓库根）。</param>
    /// <returns>通过 ⇒ 空串；否则原因码（含 <c>:detail</c>）。</returns>
    internal string Verify(string? sourceRoot)
    {
        if (!string.Equals(Algorithm, CanonicalJson.Algorithm, StringComparison.Ordinal))
        {
            return SurfaceDeclarationPolicy.CodeProvenanceInvalid + ":algorithm=" + Algorithm;
        }

        if (string.IsNullOrWhiteSpace(sourceRoot))
        {
            return SurfaceDeclarationPolicy.CodeProvenanceSourceRootUnknown;
        }

        var root = Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var recomputed = new List<SurfaceDeclarationProvenanceSource>(Sources.Count);
        foreach (var source in Sources)
        {
            var relative = (source.Path ?? string.Empty).Replace('\\', '/').Trim();
            if (!IsSafeRelative(relative))
            {
                return SurfaceDeclarationPolicy.CodeProvenanceInvalid + ":" + source.Path;
            }

            var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return SurfaceDeclarationPolicy.CodeProvenanceInvalid + ":" + source.Path;
            }

            if (!File.Exists(full))
            {
                return SurfaceDeclarationPolicy.CodeProvenanceSourceMissing + ":" + relative;
            }

            string text;
            try
            {
                text = File.ReadAllText(full);
            }
            catch (Exception ex)
            {
                return SurfaceDeclarationPolicy.CodeProvenanceSourceMissing + ":" + relative + "(" + ex.GetType().Name + ")";
            }

            var sha = CanonicalJson.HashUtf8(text);
            if (!string.Equals(sha, source.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return SurfaceDeclarationPolicy.CodeProvenanceStale + ":" + relative;
            }

            recomputed.Add(new SurfaceDeclarationProvenanceSource(source.Path, sha));
        }

        var digest = CanonicalJson.HashOfManifest(
            recomputed.Select(static s => new KeyValuePair<string, string>(s.Path, s.Sha256)));
        return string.Equals(digest, Digest, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : SurfaceDeclarationPolicy.CodeProvenanceDigestMismatch;
    }

    private static bool IsSafeRelative(string path)
        => path.Length > 0
           && !path.StartsWith("/", StringComparison.Ordinal)
           && !path.Contains(':')
           && !path.Split('/').Any(static segment => segment is ".." or "");

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
