using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>数据驱动视图配置提供端口：宿主用 DB/配置文件实现，内核只做解析与匹配。</summary>
public interface IViewProfileSpecProvider
{
    IReadOnlyDictionary<string, object?>? Get(string projectKey, string viewKey);

    IReadOnlyList<string> ListKeys(string projectKey);
}

public sealed record ViewProfileDefaults(
    string TaskRole = "container.task",
    string NodeRole = "machine.node",
    string HistoryRole = "container.history",
    int MaxHistories = 200,
    int MaxTasks = 500,
    int MaxNodes = 1000,
    int MaxNodesPerTask = 0);

public sealed record ViewProfileSpec(
    string ViewKey,
    string ScopeKey,
    string TaskRole,
    string NodeRole,
    string HistoryRole,
    int MaxHistories,
    int MaxTasks,
    int MaxNodes,
    int MaxNodesPerTask,
    bool OverlayPlant,
    string Source);

/// <summary>
/// 通用 pipeline 视图声明解析：请求键 → 提供方 spec → 中立默认视图；支持别名 token 匹配与备用视图键选择。
/// 不含任何业务分支/默认角色语义，全部由调用方注入前缀与默认值。
/// </summary>
public static class ViewProfileResolver
{
    public static ViewProfileSpec Resolve(
        IViewProfileSpecProvider? provider,
        string projectKey,
        string? requestedViewKey,
        string defaultViewKey,
        string viewPrefix,
        ViewProfileDefaults? defaults = null)
    {
        defaults ??= new ViewProfileDefaults();
        var key = string.IsNullOrWhiteSpace(requestedViewKey) ? defaultViewKey : requestedViewKey!.Trim();
        var instance = key.StartsWith(viewPrefix, StringComparison.OrdinalIgnoreCase)
            ? key[viewPrefix.Length..]
            : "db";
        if (instance.Length == 0) instance = "db";
        var scopeKey = SanitizeScopeKey(instance);
        var defaultOverlay = string.Equals(instance, "db", StringComparison.OrdinalIgnoreCase);
        if (provider is not null)
        {
            try
            {
                var spec = provider.Get(projectKey, key);
                if (spec is not null)
                    return FromSpec(key, scopeKey, spec, defaultOverlay, defaults);
            }
            catch
            {
                // 视图声明读取失败回落中立默认配置。
            }
        }
        return new ViewProfileSpec(
            key, scopeKey, defaults.TaskRole, defaults.NodeRole, defaults.HistoryRole,
            defaults.MaxHistories, defaults.MaxTasks, defaults.MaxNodes, defaults.MaxNodesPerTask,
            defaultOverlay, "framework-default");
    }

    public static string ResolveAlternateKey(
        IViewProfileSpecProvider? provider, string projectKey, string defaultViewKey, string viewPrefix)
    {
        if (provider is null) return defaultViewKey;
        var alternate = provider.ListKeys(projectKey)
            .FirstOrDefault(k => k.StartsWith(viewPrefix, StringComparison.OrdinalIgnoreCase)
                                 && !k.Equals(defaultViewKey, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(alternate) ? defaultViewKey : alternate!;
    }

    public static string? ResolveKeyForToken(
        IViewProfileSpecProvider? provider, string projectKey, string? token)
    {
        if (provider is null || string.IsNullOrWhiteSpace(token)) return null;
        foreach (var key in provider.ListKeys(projectKey))
        {
            var spec = provider.Get(projectKey, key);
            if (spec is null) continue;
            var named = new List<string?>
            {
                ReadString(spec, "label"), ReadString(spec, "title"), ReadString(spec, "displayName"),
            };
            named.AddRange(ReadStringList(spec, "aliases"));
            foreach (var alias in named)
            {
                if (string.IsNullOrWhiteSpace(alias)) continue;
                if (AliasMatches(token!, alias!.Trim())) return key;
            }
        }
        return null;
    }

    public static string SanitizeScopeKey(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        return builder.Length == 0 ? "db" : builder.ToString().ToLowerInvariant();
    }

    private static ViewProfileSpec FromSpec(
        string viewKey, string scopeKey, IReadOnlyDictionary<string, object?> spec,
        bool defaultOverlay, ViewProfileDefaults defaults)
    {
        var overlayText = ReadString(spec, "overlay");
        var overlayPlant = string.IsNullOrWhiteSpace(overlayText)
            ? defaultOverlay
            : overlayText!.Trim().ToLowerInvariant() switch
            {
                "none" or "false" or "off" => false,
                "llm-plant" or "plant" or "true" or "on" => true,
                _ => defaultOverlay,
            };
        var roles = ReadObject(spec, "roles");
        var taskRole = ReadString(spec, "taskRole") ?? ReadString(roles, "task");
        var nodeRole = ReadString(spec, "nodeRole") ?? ReadString(roles, "node");
        var historyRole = ReadString(spec, "historyRole") ?? ReadString(roles, "history");
        return new ViewProfileSpec(
            viewKey,
            scopeKey,
            string.IsNullOrWhiteSpace(taskRole) ? defaults.TaskRole : taskRole!,
            string.IsNullOrWhiteSpace(nodeRole) ? defaults.NodeRole : nodeRole!,
            string.IsNullOrWhiteSpace(historyRole) ? defaults.HistoryRole : historyRole!,
            ReadInt(spec, "maxHistories", defaults.MaxHistories),
            ReadInt(spec, "maxTasks", defaults.MaxTasks),
            ReadInt(spec, "maxNodes", defaults.MaxNodes),
            Math.Max(0, ReadInt(spec, "maxNodesPerTask", defaults.MaxNodesPerTask)),
            overlayPlant,
            "db");
    }

    private static bool AliasMatches(string token, string alias)
    {
        if (alias.Length == 0) return false;
        if (string.Equals(token, alias, StringComparison.OrdinalIgnoreCase)) return true;
        if (alias.Length < 3) return false;
        var index = 0;
        while ((index = token.IndexOf(alias, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var beforeOk = index == 0 || !IsAsciiWordChar(token[index - 1]);
            var afterIndex = index + alias.Length;
            var afterOk = afterIndex >= token.Length || !IsAsciiWordChar(token[afterIndex]);
            if (beforeOk && afterOk) return true;
            index++;
        }
        return false;
    }

    private static bool IsAsciiWordChar(char c)
        => c < 128 && char.IsLetterOrDigit(c);

    private static IReadOnlyList<string> ReadStringList(IReadOnlyDictionary<string, object?> spec, string key)
    {
        if (!spec.TryGetValue(key, out var value) || value is null) return Array.Empty<string>();
        if (value is IEnumerable<string> strings) return strings.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (value is JsonElement element && element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList();
        if (value is IEnumerable<object?> objects)
            return objects.Select(Convert.ToString).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!).ToList();
        return Array.Empty<string>();
    }

    private static IReadOnlyDictionary<string, object?>? ReadObject(
        IReadOnlyDictionary<string, object?>? spec, string key)
    {
        if (spec is null || !spec.TryGetValue(key, out var value) || value is null) return null;
        if (value is IReadOnlyDictionary<string, object?> typed) return typed;
        if (value is IDictionary<string, object?> dictionary)
            return dictionary.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        if (value is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
                map[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : property.Value.ToString();
            return map;
        }
        return null;
    }

    private static string? ReadString(IReadOnlyDictionary<string, object?>? spec, string key)
    {
        if (spec is null || !spec.TryGetValue(key, out var value) || value is null) return null;
        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => element.ToString(),
            };
        }
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static int ReadInt(IReadOnlyDictionary<string, object?> spec, string key, int fallback)
    {
        var text = ReadString(spec, key);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;
    }
}
