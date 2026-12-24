using System;
using System.Collections.Generic;
using System.IO;

namespace Modules.Frameworks.ToolPlatform;

public enum PathAccessError
{
    None = 0,
    Empty,
    NotRelative,
    Traversal,
    Sensitive,
    OutsideRoot,
    NotFound,
}

public readonly record struct PathAccessValidation(PathAccessError Error, string NormalizedPath = "");

public sealed record PathAccessResolution(
    PathAccessError Error,
    string FullPath = "",
    string RelativePath = "");

/// <summary>
/// 通用仓库路径访问策略：归一化、相对路径约束、越界/敏感段/根包含判定与受控文件枚举。
/// 只返回通用错误枚举与通用路径结果，错误码与文案由宿主适配层映射。
/// </summary>
public static class PathAccessPolicy
{
    public static bool IsRootedOrDriveRelative(string path)
    {
        if (Path.IsPathRooted(path)) return true;
        return path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';
    }

    public static PathAccessValidation ValidateRelative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new PathAccessValidation(PathAccessError.Empty);
        var trimmed = path!.Trim();
        if (IsRootedOrDriveRelative(trimmed))
            return new PathAccessValidation(PathAccessError.NotRelative);
        var normalized = trimmed.Replace('\\', '/');
        foreach (var segment in normalized.Split('/'))
        {
            if (segment == "..")
                return new PathAccessValidation(PathAccessError.Traversal);
        }
        if (RepoPath.IsSensitive(normalized))
            return new PathAccessValidation(PathAccessError.Sensitive);
        return new PathAccessValidation(PathAccessError.None, normalized);
    }

    public static PathAccessResolution ResolveInRepo(
        string? repoRoot,
        string? candidate,
        bool allowAbsolute = true,
        bool mustExist = false)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return new PathAccessResolution(PathAccessError.Empty);
        var trimmed = candidate!.Trim().Replace('\\', '/');
        if (!allowAbsolute && IsRootedOrDriveRelative(trimmed))
            return new PathAccessResolution(PathAccessError.NotRelative);
        foreach (var segment in trimmed.Split('/'))
        {
            if (segment == "..")
                return new PathAccessResolution(PathAccessError.Traversal);
        }
        if (!RepoPath.TryResolveRepoPath(repoRoot, trimmed, out var relative, out var full))
            return new PathAccessResolution(PathAccessError.OutsideRoot);
        if (RepoPath.IsSensitive(relative))
            return new PathAccessResolution(PathAccessError.Sensitive);
        if (mustExist && !File.Exists(full) && !Directory.Exists(full))
            return new PathAccessResolution(PathAccessError.NotFound);
        return new PathAccessResolution(PathAccessError.None, full, relative);
    }

    public static string? ToRepoRelative(string? repoRoot, string? fullPath)
    {
        var repoFull = Path.GetFullPath(repoRoot!);
        var full = Path.GetFullPath(fullPath!);
        if (!IsUnderRoot(repoFull, full))
            return null;
        if (string.Equals(repoFull, full, StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var relative = full.Substring(repoFull.Length).TrimStart('\\', '/');
        return relative.Replace('\\', '/');
    }

    public static IEnumerable<string> EnumerateFilesDepth(string root, int maxDepth)
    {
        if (!Directory.Exists(root))
            yield break;

        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (dir, depth) = pending.Pop();
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { files = Array.Empty<string>(); }
            foreach (var file in files)
                yield return file;

            if (depth >= maxDepth)
                continue;

            string[] dirs;
            try { dirs = Directory.GetDirectories(dir); }
            catch { dirs = Array.Empty<string>(); }
            for (var i = dirs.Length - 1; i >= 0; i--)
                pending.Push((dirs[i], depth + 1));
        }
    }

    private static bool IsUnderRoot(string repoFull, string full)
    {
        if (string.Equals(repoFull, full, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = repoFull.EndsWith(Path.DirectorySeparatorChar)
            ? repoFull
            : repoFull + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
