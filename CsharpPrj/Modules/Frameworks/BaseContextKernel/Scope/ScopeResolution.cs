namespace Modules.Frameworks.BaseContextKernel;

public enum ScopeResolutionSource
{
    Fallback = 0,
    PathRule = 1,
    ModuleResolver = 2,
    Explicit = 3,
}

/// <summary>作用域解析结果：携带来源与置信度，便于审计“为何落到 general”。</summary>
public sealed record ScopeResolution
{
    public required BaseScopeKey Scope { get; init; }
    public ScopeResolutionSource Source { get; init; } = ScopeResolutionSource.Fallback;
    public double Confidence { get; init; } = 0.2;
    public string? Provenance { get; init; }

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Scope);
        if (Confidence is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(Confidence));
    }
}

/// <summary>作用域解析请求：来自请求计划/环境/仓库与可选路径提示。</summary>
public sealed record ScopeResolutionRequest
{
    public required string TaskKey { get; init; }
    public string? ProjectKey { get; init; }
    public string? ModuleKey { get; init; }
    public string? ObjectKey { get; init; }
    public string? TaskFamily { get; init; }
    public string? RepoName { get; init; }
    public string? ContextFormId { get; init; }
    public string? TemplateId { get; init; }
    public string? Prompt { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, string?>? Metadata { get; init; }

    public string? MetadataValue(string key)
        => Metadata is not null && Metadata.TryGetValue(key, out var value) ? value : null;
}

/// <summary>业务/路径作用域解析器端口：只做确定性规则，不访问存储。</summary>
public interface IScopeResolver
{
    string Name { get; }

    /// <summary>数值越小越优先。</summary>
    int Priority { get; }

    ScopeResolution? Resolve(ScopeResolutionRequest request);
}

/// <summary>
/// 作用域解析链：请求显式字段 > 注册解析器（按 Priority）> project/general 兜底。
/// 兜底必须标记低置信度，禁止把未解析作用域伪装成显式结果。
/// </summary>
public static class ScopeResolutionPipeline
{
    public const string GeneralTaskFamily = "general";
    public const string DefaultModuleKey = "general";

    public static ScopeResolution Resolve(
        ScopeResolutionRequest request,
        IEnumerable<IScopeResolver>? resolvers = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.TaskKey)) throw new ArgumentException("scope-request-task-key-empty");

        var explicitResolution = TryResolveExplicit(request);
        if (explicitResolution is not null) return explicitResolution;

        if (resolvers is not null)
        {
            foreach (var resolver in resolvers.Where(r => r is not null).OrderBy(r => r.Priority).ThenBy(r => r.Name, StringComparer.Ordinal))
            {
                ScopeResolution? resolution;
                try
                {
                    resolution = resolver.Resolve(request);
                }
                catch
                {
                    continue;
                }

                if (resolution is null) continue;
                try
                {
                    resolution.Validate();
                }
                catch
                {
                    continue;
                }

                var source = resolution.Source == ScopeResolutionSource.Fallback
                    ? ScopeResolutionSource.ModuleResolver
                    : resolution.Source;
                return resolution with
                {
                    Source = source,
                    Confidence = resolution.Confidence <= 0 ? 0.6 : resolution.Confidence,
                    Provenance = string.IsNullOrWhiteSpace(resolution.Provenance)
                        ? resolver.Name
                        : resolver.Name + ":" + resolution.Provenance,
                };
            }
        }

        return ResolveFallback(request);
    }

    private static ScopeResolution? TryResolveExplicit(ScopeResolutionRequest request)
    {
        var hasStructuredHint = !string.IsNullOrWhiteSpace(request.ModuleKey)
            || !string.IsNullOrWhiteSpace(request.ObjectKey)
            || !string.IsNullOrWhiteSpace(request.TaskFamily)
            || !string.IsNullOrWhiteSpace(request.ContextFormId)
            || !string.IsNullOrWhiteSpace(request.TemplateId);
        if (!hasStructuredHint) return null;
        if (string.IsNullOrWhiteSpace(request.ProjectKey)) return null;

        var project = NormalizeKey(request.ProjectKey);
        var module = CleanKey(request.ModuleKey);
        if (!string.IsNullOrWhiteSpace(module) && string.Equals(module, "global", StringComparison.OrdinalIgnoreCase))
            module = null;
        var objectKey = CleanKey(request.ObjectKey) ?? CleanKey(request.ContextFormId);
        if (objectKey is not null && module is null) module = DefaultModuleKey;
        var taskFamily = CleanKey(request.TaskFamily)
            ?? CleanKey(request.TemplateId)
            ?? CleanKey(request.ContextFormId)
            ?? module
            ?? GeneralTaskFamily;

        var scope = new BaseScopeKey(project, taskFamily, module, objectKey);
        var provenance = "request-fields";
        if (!string.IsNullOrWhiteSpace(request.ModuleKey)) provenance += ";module=" + module;
        if (!string.IsNullOrWhiteSpace(request.ObjectKey) || !string.IsNullOrWhiteSpace(request.ContextFormId))
            provenance += ";object=" + objectKey;
        if (!string.IsNullOrWhiteSpace(request.TaskFamily) || !string.IsNullOrWhiteSpace(request.TemplateId))
            provenance += ";taskFamily=" + taskFamily;
        return new ScopeResolution
        {
            Scope = scope,
            Source = ScopeResolutionSource.Explicit,
            Confidence = 0.95,
            Provenance = provenance,
        };
    }

    private static ScopeResolution ResolveFallback(ScopeResolutionRequest request)
    {
        var project = CleanKey(request.ProjectKey) ?? CleanKey(request.RepoName) ?? "default";
        var scope = new BaseScopeKey(project, GeneralTaskFamily);
        return new ScopeResolution
        {
            Scope = scope,
            Source = ScopeResolutionSource.Fallback,
            Confidence = 0.2,
            Provenance = "no-structured-scope;project=" + project,
        };
    }

    private static string NormalizeKey(string value) => value.Trim().ToLowerInvariant();

    private static string? CleanKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().ToLowerInvariant();
    }
}
