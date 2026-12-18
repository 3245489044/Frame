using System.Text.RegularExpressions;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>规则化作用域解析配置：业务路径/关键词/对象令牌由宿主以数据注入，内核不内嵌领域词。</summary>
public sealed record ScopeRule(
    string Name,
    int Priority,
    string? ModuleKey = null,
    string? ObjectKey = null,
    string? TaskFamily = null,
    IReadOnlyList<string>? PathPrefixes = null,
    IReadOnlyList<string>? PathContains = null,
    IReadOnlyList<string>? Keywords = null,
    IReadOnlyList<string>? ObjectTokenPrefixes = null,
    double Confidence = 0.8)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("scope-rule-name-empty");
        if (Confidence is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(Confidence));
    }
}

/// <summary>
/// 数据驱动的规则作用域解析器：按 Priority 匹配路径/关键词，推导 module/object/taskFamily，
/// 输出命中规则列表作为 provenance；纯确定性规则，不访问存储。
/// </summary>
public sealed class ScopeRuleResolver : IScopeResolver
{
    private readonly IReadOnlyList<ScopeRule> _rules;

    public ScopeRuleResolver(IEnumerable<ScopeRule> rules, string name = "scope-rules", int priority = 200)
    {
        _rules = (rules ?? throw new ArgumentNullException(nameof(rules)))
            .Where(r => r is not null)
            .ToList();
        foreach (var rule in _rules) rule.Validate();
        Name = string.IsNullOrWhiteSpace(name) ? "scope-rules" : name;
        Priority = priority;
    }

    public string Name { get; }

    public int Priority { get; }

    public ScopeResolution? Resolve(ScopeResolutionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prompt = ((request.Prompt ?? string.Empty) + "\n" + (request.TaskKey ?? string.Empty)).ToLowerInvariant();
        var paths = (request.Paths ?? Array.Empty<string>())
            .Select(p => (p ?? string.Empty).Replace('\\', '/').ToLowerInvariant())
            .Where(p => p.Length > 0)
            .ToList();
        var matched = new List<ScopeRule>();
        var matchedViaPath = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var rule in _rules.OrderBy(r => r.Priority).ThenBy(r => r.Name, StringComparer.Ordinal))
        {
            if (Matches(rule, prompt, paths, out var viaPath))
            {
                matched.Add(rule);
                matchedViaPath[rule.Name] = viaPath;
            }
        }
        if (matched.Count == 0) return null;

        var primary = matched[0];
        var module = primary.ModuleKey;
        string? objectKey = primary.ObjectKey;
        string? taskFamily = primary.TaskFamily;
        foreach (var next in matched.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(module) && !string.IsNullOrWhiteSpace(next.ModuleKey))
                module = next.ModuleKey;
            if (string.IsNullOrWhiteSpace(objectKey) && !string.IsNullOrWhiteSpace(next.ObjectKey))
                objectKey = next.ObjectKey;
            if (string.IsNullOrWhiteSpace(taskFamily) && !string.IsNullOrWhiteSpace(next.TaskFamily))
                taskFamily = next.TaskFamily;
            if (!string.IsNullOrWhiteSpace(module) && !string.IsNullOrWhiteSpace(objectKey)
                && !string.IsNullOrWhiteSpace(taskFamily)) break;
        }

        if (string.IsNullOrWhiteSpace(objectKey))
        {
            foreach (var rule in matched)
            {
                objectKey = ExtractObjectToken(rule, request.Paths, prompt);
                if (!string.IsNullOrWhiteSpace(objectKey)) break;
            }
        }

        if (string.IsNullOrWhiteSpace(module) && string.IsNullOrWhiteSpace(taskFamily)) return null;
        var project = string.IsNullOrWhiteSpace(request.ProjectKey)
            ? "default"
            : request.ProjectKey!.Trim().ToLowerInvariant();
        var family = string.IsNullOrWhiteSpace(taskFamily)
            ? (!string.IsNullOrWhiteSpace(module) ? module! : ScopeResolutionPipeline.GeneralTaskFamily)
            : taskFamily!.Trim().ToLowerInvariant();
        var scope = new BaseScopeKey(project, family, module, objectKey);
        return new ScopeResolution
        {
            Scope = scope,
            Source = matchedViaPath.TryGetValue(primary.Name, out var pathMatched) && pathMatched
                ? ScopeResolutionSource.PathRule
                : ScopeResolutionSource.ModuleResolver,
            Confidence = matched.Max(r => r.Confidence),
            Provenance = "rules=" + string.Join(",", matched.Select(r => r.Name))
                + (module is null ? string.Empty : ";module=" + module)
                + (objectKey is null ? string.Empty : ";object=" + objectKey),
        };
    }

    private static bool Matches(ScopeRule rule, string prompt, List<string> paths, out bool viaPath)
    {
        viaPath = false;
        if (rule.PathPrefixes is { Count: > 0 })
        {
            foreach (var prefix in rule.PathPrefixes)
            {
                var normalized = (prefix ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
                if (normalized.Length > 0 && paths.Any(p => MatchesPathPrefix(p, normalized)))
                {
                    viaPath = true;
                    return true;
                }
            }
        }
        if (rule.PathContains is { Count: > 0 })
        {
            foreach (var part in rule.PathContains)
            {
                var normalized = (part ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
                if (normalized.Length > 0 && paths.Any(p => p.Contains(normalized, StringComparison.Ordinal)))
                {
                    viaPath = true;
                    return true;
                }
            }
        }
        if (rule.Keywords is { Count: > 0 })
        {
            return rule.Keywords.Any(k => !string.IsNullOrWhiteSpace(k)
                && prompt.Contains(k.Trim().ToLowerInvariant(), StringComparison.Ordinal));
        }
        return false;
    }

    private static bool MatchesPathPrefix(string path, string prefix)
    {
        if (prefix.EndsWith('/')) return path.StartsWith(prefix, StringComparison.Ordinal) || path.Contains(prefix, StringComparison.Ordinal);
        if (prefix.StartsWith("**/")) return path.Contains(prefix[2..], StringComparison.Ordinal);
        return path.Equals(prefix, StringComparison.Ordinal)
            || path.StartsWith(prefix + "/", StringComparison.Ordinal)
            || path.Contains("/" + prefix, StringComparison.Ordinal);
    }

    private static string? ExtractObjectToken(ScopeRule rule, IReadOnlyList<string>? paths, string prompt)
    {
        if (rule.ObjectTokenPrefixes is not { Count: > 0 }) return null;
        var haystack = string.Join("\n", (paths ?? Array.Empty<string>()).Prepend(prompt));
        foreach (var prefix in rule.ObjectTokenPrefixes)
        {
            if (string.IsNullOrWhiteSpace(prefix)) continue;
            var match = Regex.Match(haystack, "(?<![a-z0-9_-])" + Regex.Escape(prefix.Trim().ToLowerInvariant()) + "[a-z0-9][a-z0-9_.-]*",
                RegexOptions.IgnoreCase);
            if (match.Success) return match.Value.ToLowerInvariant();
        }
        return null;
    }
}
