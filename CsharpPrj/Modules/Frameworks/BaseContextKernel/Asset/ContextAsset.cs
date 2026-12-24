namespace Modules.Frameworks.BaseContextKernel;

public static class ContextAssetKinds
{
    public const string ToolResult = "tool_result";
    public const string FileSnapshot = "file_snapshot";
    public const string Verification = "verification";
    public const string Finding = "finding";
    public const string OpenQuestion = "open_question";
    public const string Artifact = "artifact";
}

public enum ContextAssetStatus
{
    Active = 0,
    Stale = 1,
    Superseded = 2,
    Expired = 3,
}

public enum ContextAssetVisibility
{
    Task = 0,
    Object = 1,
    Module = 2,
    Project = 3,
    Global = 4,
}

/// <summary>资产可见性唯一判定点：Task 仅同源任务；Object/Module/Project 按作用域继承；默认拒绝。</summary>
public static class ContextAssetVisibilityPolicy
{
    public static ContextAssetVisibility Parse(string? value)
    {
        var text = (value ?? string.Empty).Trim().ToLowerInvariant();
        return text switch
        {
            "task" or "private" => ContextAssetVisibility.Task,
            "object" => ContextAssetVisibility.Object,
            "module" or "roottask" => ContextAssetVisibility.Module,
            "project" or "shared" => ContextAssetVisibility.Project,
            "global" => ContextAssetVisibility.Global,
            _ => ContextAssetVisibility.Task,
        };
    }

    public static string ToStorageString(ContextAssetVisibility visibility)
        => visibility switch
        {
            ContextAssetVisibility.Task => "task",
            ContextAssetVisibility.Object => "object",
            ContextAssetVisibility.Module => "module",
            ContextAssetVisibility.Project => "project",
            ContextAssetVisibility.Global => "global",
            _ => "task",
        };

    public static ContextAssetStatus ParseStatus(string? value)
    {
        var text = (value ?? string.Empty).Trim().ToLowerInvariant();
        return text switch
        {
            "stale" => ContextAssetStatus.Stale,
            "superseded" => ContextAssetStatus.Superseded,
            "expired" => ContextAssetStatus.Expired,
            _ => ContextAssetStatus.Active,
        };
    }

    public static string ToStorageStatus(ContextAssetStatus status)
        => status switch
        {
            ContextAssetStatus.Active => "active",
            ContextAssetStatus.Stale => "stale",
            ContextAssetStatus.Superseded => "superseded",
            ContextAssetStatus.Expired => "expired",
            _ => "active",
        };

    /// <summary>
    /// 判定资产对本次查询是否可见。
    /// 旧数据（entryScope 为空）按既有共享语义兼容；新数据必须带作用域并执行继承隔离。
    /// </summary>
    public static bool IsVisible(
        ContextAssetVisibility visibility,
        BaseScopeRef? entryScope,
        string? createdByTaskKey,
        string? queryTaskKey,
        BaseScopeKey? queryScope)
    {
        if (!Enum.IsDefined(visibility)) return false;
        switch (visibility)
        {
            case ContextAssetVisibility.Task:
                return !string.IsNullOrWhiteSpace(createdByTaskKey)
                    && !string.IsNullOrWhiteSpace(queryTaskKey)
                    && string.Equals(createdByTaskKey, queryTaskKey, StringComparison.Ordinal);
            case ContextAssetVisibility.Object:
                return entryScope is not null
                    && queryScope is not null
                    && queryScope.ObjectKey is not null
                    && queryScope.ContainsScope(entryScope);
            case ContextAssetVisibility.Module:
                if (entryScope is null) return true;
                if (entryScope.Kind is BaseScopeKind.Global or BaseScopeKind.Project) return true;
                return queryScope is not null
                    && queryScope.ModuleKey is not null
                    && queryScope.ContainsScope(entryScope);
            case ContextAssetVisibility.Project:
                if (entryScope is null) return true;
                if (entryScope.Kind == BaseScopeKind.Global) return true;
                return queryScope is not null && queryScope.ContainsScope(entryScope);
            case ContextAssetVisibility.Global:
                return true;
            default:
                return false;
        }
    }

    /// <summary>可见性层级序：数值越大范围越宽；未知值按 Task 处理。</summary>
    public static int VisibilityRank(string? visibility)
        => (visibility ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "task" or "private" => 0,
            "project" or "shared" => 1,
            "module" or "roottask" => 2,
            "object" => 3,
            "global" => 4,
            _ => 0,
        };
    }
}

/// <summary>由规范化事实投影出的资产草稿（资产 ID / 存储由宿主适配）。</summary>
public sealed record ContextAssetDraft(
    string Kind,
    string? SourceKind,
    string? SourceRef,
    string? Path,
    string? Range,
    string? ContentDigest,
    string? SourceDigest,
    string? Summary,
    string? PayloadRef,
    int TokenEstimate,
    double Confidence,
    string Verification,
    string? CreatedByTaskKey,
    string? CreatedByRunId,
    string? ScopeKind,
    string? ScopeKey,
    ContextAssetVisibility Visibility,
    ContextAssetStatus Status,
    string? ModuleKey,
    string? Pack,
    string? FormId,
    IReadOnlyList<string> Tags,
    string? PayloadText = null,
    int SchemaVersion = 1);

public interface IAssetProjector
{
    IReadOnlyList<ContextAssetDraft> Project(RuntimeEvidence evidence, BaseScopeKey scope);
}

/// <summary>
/// 证据→资产映射器：把工具证据提升为 file_snapshot/verification/artifact/finding/open_question 等类型化资产；
/// 原始工具输出只保留为 Task 私有 tool_result 证据。
/// </summary>
public sealed class EvidenceAssetProjector : IAssetProjector
{
    private const int MaxSummaryChars = 1000;

    public IReadOnlyList<ContextAssetDraft> Project(RuntimeEvidence evidence, BaseScopeKey scope)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(scope);
        if (evidence.Kind == RuntimeEvidenceKind.File && string.IsNullOrWhiteSpace(evidence.Path))
            return Array.Empty<ContextAssetDraft>();

        var digest = !string.IsNullOrWhiteSpace(evidence.ContentDigest)
            ? evidence.ContentDigest!
            : ContentDigest.ComputeUtf8(evidence.Summary ?? evidence.Path ?? evidence.SourceRef ?? evidence.EvidenceId).ToString();
        var tags = NormalizeTags(evidence, scope);
        var summary = Bound(evidence.Summary, MaxSummaryChars);
        var tokenEstimate = Math.Max(1, (summary?.Length ?? 0) / 4);
        var payloadText = evidence.Summary;

        ContextAssetDraft Make(string kind, string? scopeKind, string? scopeKey, ContextAssetVisibility visibility,
            string verification, string? sourceDigest = null, string? summaryText = null, string? path = null,
            bool changed = false)
        {
            var finalTags = changed
                ? tags.Concat(new[] { "changed" }).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : tags;
            return new ContextAssetDraft(
                Kind: kind,
                SourceKind: evidence.SourceKind,
                SourceRef: evidence.SourceRef,
                Path: path ?? evidence.Path,
                Range: evidence.Range,
                ContentDigest: digest,
                SourceDigest: sourceDigest ?? evidence.SourceDigest,
                Summary: Bound(summaryText ?? summary, MaxSummaryChars),
                PayloadRef: evidence.PayloadRef,
                TokenEstimate: tokenEstimate,
                Confidence: evidence.Confidence,
                Verification: verification,
                CreatedByTaskKey: evidence.TaskKey,
                CreatedByRunId: evidence.RunId,
                ScopeKind: scopeKind,
                ScopeKey: scopeKey,
                Visibility: visibility,
                Status: ContextAssetStatus.Active,
                ModuleKey: evidence.ModuleKey ?? scope.ModuleKey,
                Pack: evidence.Pack,
                FormId: evidence.FormId,
                Tags: finalTags,
                PayloadText: payloadText);
        }

        switch (evidence.Kind)
        {
            case RuntimeEvidenceKind.ToolResult:
            {
                var (kind, key) = ScopedKey(BaseScopeRef.Project(scope.ProjectKey));
                return new[]
                {
                    Make(ContextAssetKinds.ToolResult, kind, key, ContextAssetVisibility.Task, evidence.Verification),
                };
            }
            case RuntimeEvidenceKind.File:
            {
                var (kind, key, visibility) = SharedScope(scope);
                return new[]
                {
                    Make(ContextAssetKinds.FileSnapshot, kind, key, visibility,
                        string.IsNullOrWhiteSpace(evidence.Verification) ? "observed" : evidence.Verification,
                        sourceDigest: evidence.SourceDigest ?? digest),
                };
            }
            case RuntimeEvidenceKind.Verification:
            {
                var (kind, key, visibility) = SharedScope(scope);
                var verification = evidence.Verification;
                if (string.IsNullOrWhiteSpace(verification) || verification == "unverified")
                {
                    verification = evidence.Passed == true ? "verified" : evidence.Passed == false ? "failed" : "candidate";
                }

                return new[]
                {
                    Make(ContextAssetKinds.Verification, kind, key, visibility, verification,
                        summaryText: evidence.Command is null ? summary : evidence.Command + " :: " + (summary ?? string.Empty)),
                };
            }
            case RuntimeEvidenceKind.Artifact:
            {
                var (kind, key, visibility) = SharedScope(scope);
                return new[]
                {
                    Make(ContextAssetKinds.Artifact, kind, key, visibility,
                        string.IsNullOrWhiteSpace(evidence.Verification) ? "candidate" : evidence.Verification,
                        changed: evidence.Changed),
                };
            }
            case RuntimeEvidenceKind.Finding:
            {
                var (kind, key, visibility) = FindingScope(scope);
                return new[]
                {
                    Make(ContextAssetKinds.Finding, kind, key, visibility,
                        string.IsNullOrWhiteSpace(evidence.Verification) ? "candidate" : evidence.Verification),
                };
            }
            case RuntimeEvidenceKind.OpenQuestion:
            {
                var (kind, key, visibility) = FindingScope(scope);
                return new[]
                {
                    Make(ContextAssetKinds.OpenQuestion, kind, key, visibility, "candidate"),
                };
            }
            default:
                return Array.Empty<ContextAssetDraft>();
        }
    }

    private static (string Kind, string Key, ContextAssetVisibility Visibility) SharedScope(BaseScopeKey scope)
    {
        if (!string.IsNullOrWhiteSpace(scope.ModuleKey))
        {
            var scopeRef = BaseScopeRef.Module(scope.ProjectKey, scope.ModuleKey!);
            return (KindText(scopeRef.Kind), scopeRef.Key, ContextAssetVisibility.Module);
        }

        var projectRef = BaseScopeRef.Project(scope.ProjectKey);
        return (KindText(projectRef.Kind), projectRef.Key, ContextAssetVisibility.Project);
    }

    private static (string Kind, string Key, ContextAssetVisibility Visibility) FindingScope(BaseScopeKey scope)
    {
        if (!string.IsNullOrWhiteSpace(scope.ModuleKey) && !string.IsNullOrWhiteSpace(scope.ObjectKey))
        {
            var scopeRef = BaseScopeRef.Object(scope.ProjectKey, scope.ModuleKey!, scope.ObjectKey!);
            return (KindText(scopeRef.Kind), scopeRef.Key, ContextAssetVisibility.Object);
        }

        return SharedScope(scope);
    }

    private static (string Kind, string Key) ScopedKey(BaseScopeRef scopeRef)
        => (KindText(scopeRef.Kind), scopeRef.Key);

    private static string KindText(BaseScopeKind kind) => kind.ToString().ToLowerInvariant();

    private static List<string> NormalizeTags(RuntimeEvidence evidence, BaseScopeKey scope)
    {
        var tags = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var text = value!.Trim();
            if (text.Length > 80) return;
            if (!tags.Contains(text, StringComparer.OrdinalIgnoreCase)) tags.Add(text);
        }

        Add(evidence.Kind.ToString().ToLowerInvariant());
        Add(evidence.Tool);
        Add(scope.ModuleKey);
        Add(scope.ObjectKey);
        foreach (var tag in evidence.Tags) Add(tag);
        return tags;
    }

    private static string? Bound(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text!.Length <= max ? text : text[..max];
    }
}
