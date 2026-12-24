using System;
using System.IO;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 仓库相对路径解析与安全读取唯一入口：拒绝越界路径、统一分隔符，读取摘要复用 <see cref="ContentDigest"/>。
/// </summary>
public static class RepoPath
{
    public const long DefaultMaxReadBytes = 1024 * 1024;

    public static bool TryResolveRepoPath(string? repoRoot, string? path, out string relative, out string full)
    {
        relative = string.Empty;
        full = string.Empty;
        if (string.IsNullOrWhiteSpace(repoRoot) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var root = Path.GetFullPath(repoRoot!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var raw = path!.Trim().Replace('\\', '/');
            if (raw.Length == 0) return false;
            var normalized = raw.Replace('/', Path.DirectorySeparatorChar);
            var candidate = Path.IsPathRooted(normalized)
                ? Path.GetFullPath(normalized)
                : Path.GetFullPath(Path.Combine(root, normalized));
            if (!string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)
                && !candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
            if (ContainsReparsePoint(root, candidate)) return false;
            var rel = Path.GetRelativePath(root, candidate).Replace('\\', '/');
            if (rel == ".." || rel.StartsWith("../", StringComparison.Ordinal)) return false;
            relative = rel;
            full = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool ContainsReparsePoint(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        if (string.IsNullOrEmpty(relative) || relative == ".") return false;
        var current = root;
        foreach (var segment in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                try
                {
                    var linkTarget = new FileInfo(current).LinkTarget ?? new DirectoryInfo(current).LinkTarget;
                    if (!string.IsNullOrEmpty(linkTarget)) return true;
                }
                catch
                {
                    return true;
                }
                break;
            }
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    public static bool TryReadRepoFile(
        string? repoRoot,
        string? path,
        long maxBytes,
        out byte[] bytes,
        bool allowEmpty = false)
    {
        bytes = Array.Empty<byte>();
        if (!TryResolveRepoPath(repoRoot, path, out _, out var full)) return false;
        try
        {
            if (!File.Exists(full)) return false;
            var info = new FileInfo(full);
            if (info.Length > maxBytes || (!allowEmpty && info.Length == 0)) return false;
            bytes = File.ReadAllBytes(full);
            return true;
        }
        catch
        {
            bytes = Array.Empty<byte>();
            return false;
        }
    }

    public static string NormalizeDisplayPath(string? path)
        => string.IsNullOrWhiteSpace(path) ? string.Empty : path!.Trim().Replace('\\', '/');

    /// <summary>
    /// 资产/模块路径显示规范化：统一 '/'、去前导 "./"、去首尾 '/'（非安全守卫；安全校验由调用方执行）。
    /// </summary>
    public static string NormalizeAssetPath(string? path)
    {
        var text = NormalizeDisplayPath(path);
        while (text.StartsWith("./", StringComparison.Ordinal)) text = text[2..];
        text = text.TrimStart('/');
        while (text.Length > 1 && text.EndsWith("/", StringComparison.Ordinal)) text = text[..^1];
        return text;
    }

    private static readonly string[] SensitivePatterns =
    {
        ".env", "credentials", "secret", "id_rsa", ".git/", ".ssh/",
    };

    private static readonly string[] NoisySegments =
    {
        "/obj/", "/bin/", "/node_modules/", "/dist/", "/.vs/", "/testresults/",
    };

    public static bool IsSensitive(string relativePath)
    {
        var lower = relativePath.ToLowerInvariant();
        foreach (var pattern in SensitivePatterns)
        {
            if (lower.Contains(pattern)) return true;
        }
        return false;
    }

    public static bool IsNoisy(string relativePath)
    {
        var normalized = "/" + relativePath.ToLowerInvariant().Replace('\\', '/');
        foreach (var segment in NoisySegments)
        {
            if (normalized.Contains(segment)) return true;
        }
        return false;
    }
}
