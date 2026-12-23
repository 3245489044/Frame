#nullable enable

using System.Reflection;
using System.Text.Json;

namespace Share.JsonSource;

/// <summary>配置资源加载唯一入口：仓库/输出目录候选路径优先，缺失时回退内嵌资源。</summary>
public static class ConfigResource
{
    public static string ReadText(
        string? repoRoot,
        string relativePath,
        string embeddedResource,
        Assembly assembly,
        string missingPrefix)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var normalized = (relativePath ?? string.Empty).Trim().Replace('\\', '/');
        var native = normalized.Replace('/', Path.DirectorySeparatorChar);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            candidates.Add(Path.Combine(repoRoot!, "Projects", "Plug", "Agent", native));
            candidates.Add(Path.Combine(repoRoot!, native));
        }
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 8 && !string.IsNullOrWhiteSpace(dir); i++)
        {
            candidates.Add(Path.Combine(dir, "Projects", "Plug", "Agent", native));
            candidates.Add(Path.Combine(dir, native));
            dir = Path.GetDirectoryName(dir);
        }
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        using var stream = assembly.GetManifestResourceStream(embeddedResource)
            ?? throw new InvalidOperationException(missingPrefix + ": " + normalized);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string RequiredString(JsonElement element, string name, string invalidPrefix)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException(invalidPrefix + ": missing " + name);
        return value.GetString()!;
    }
}
