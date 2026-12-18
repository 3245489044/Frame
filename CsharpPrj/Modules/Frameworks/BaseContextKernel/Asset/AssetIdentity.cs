using System.Text;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>跨宿主资产路径规范化：统一为正斜杠、去除冗余段；可选工作区根将绝对路径收敛为相对路径。</summary>
public static class CanonicalAssetPath
{
    public static string Normalize(string? path, string? workspaceRoot = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var text = path!.Trim().Replace('\\', '/');
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            var root = workspaceRoot!.Trim().Replace('\\', '/').TrimEnd('/');
            if (root.Length > 0 && text.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                text = text[(root.Length + 1)..];
        }

        var rooted = text.StartsWith('/') || (text.Length >= 2 && text[1] == ':');
        var stack = new List<string>();
        foreach (var segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (stack.Count > 0 && stack[^1] != "..") stack.RemoveAt(stack.Count - 1);
                else if (!rooted) stack.Add("..");
                continue;
            }
            stack.Add(segment);
        }

        var joined = string.Join("/", stack);
        if (rooted)
        {
            if (text.Length >= 2 && text[1] == ':') return text[..2].ToLowerInvariant() + "/" + joined;
            return "/" + joined;
        }
        return joined.TrimStart('/');
    }
}

/// <summary>资产来源引用：同一 canonical 资产可被多个任务/运行/工具调用引用。</summary>
public sealed record AssetSourceRef(
    string SourceKind,
    string? TaskKey,
    string? RunId,
    string? SourceRef,
    string? SourceDigest = null,
    DateTimeOffset? ObservedAtUtc = null)
{
    public string Identity => string.Join("\u001f",
        (SourceKind ?? string.Empty).Trim(),
        (TaskKey ?? string.Empty).Trim(),
        (RunId ?? string.Empty).Trim(),
        (SourceRef ?? string.Empty).Trim(),
        (SourceDigest ?? string.Empty).Trim());
}

/// <summary>
/// 规范化资产身份：同一作用域、类型、规范路径、范围与内容摘要得到同一 canonical key，
/// 消除绝对/相对路径、重复来源、包装元数据造成的资产主体重复。
/// </summary>
public static class AssetIdentity
{
    public static ContentDigest ComputeCanonicalKey(
        string kind,
        BaseScopeRef? scope,
        string? path,
        string? range,
        string? contentDigest,
        string? workspaceRoot = null)
    {
        if (string.IsNullOrWhiteSpace(kind)) throw new ArgumentException("asset-kind-empty", nameof(kind));
        if (string.IsNullOrWhiteSpace(contentDigest)) throw new ArgumentException("asset-content-digest-empty", nameof(contentDigest));
        var canonicalPath = CanonicalAssetPath.Normalize(path, workspaceRoot);
        var builder = new StringBuilder();
        builder.Append(kind.Trim().ToLowerInvariant()).Append('\u001f');
        builder.Append(scope?.CanonicalKey ?? string.Empty).Append('\u001f');
        builder.Append(canonicalPath).Append('\u001f');
        builder.Append((range ?? string.Empty).Trim().ToLowerInvariant()).Append('\u001f');
        builder.Append(contentDigest!.Trim().ToLowerInvariant());
        return ContentDigest.ComputeUtf8(builder.ToString());
    }

    public static string ComputeCanonicalKeyString(
        string kind,
        BaseScopeRef? scope,
        string? path,
        string? range,
        string? contentDigest,
        string? workspaceRoot = null)
        => ComputeCanonicalKey(kind, scope, path, range, contentDigest, workspaceRoot).ToString();
}
