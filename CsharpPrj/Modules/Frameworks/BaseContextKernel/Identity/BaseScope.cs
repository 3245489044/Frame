namespace Modules.Frameworks.BaseContextKernel;

/// <summary>基础上下文作用域层级（继承顺序：Global → Project → Module → Object）。</summary>
public enum BaseScopeKind
{
    Global = 0,
    Project = 1,
    Module = 2,
    Object = 3,
}

/// <summary>基础上下文条目的可见范围（默认 Project；Private 只允许来源任务自身读取）。</summary>
public enum BaseContextVisibility
{
    Private = 0,
    Object = 1,
    Module = 2,
    Project = 3,
    Global = 4,
}

/// <summary>规范化作用域引用：Global / Project / Module / Object，CanonicalKey 是持久化与匹配的唯一键。</summary>
public sealed record BaseScopeRef
{
    public BaseScopeRef(BaseScopeKind kind, string key)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentException("base-scope-kind-invalid:" + kind, nameof(kind));
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("base-scope-key-empty", nameof(key));
        Kind = kind;
        Key = key.Trim();
    }

    public BaseScopeKind Kind { get; }

    /// <summary>作用域键（Global = "*"；Project = projectKey；Module = project/module；Object = project/module/object）。</summary>
    public string Key { get; }

    public string CanonicalKey => Kind.ToString().ToLowerInvariant() + ":" + Key;

    /// <summary>宿主持久化用作用域类型（global/project/module/object）。</summary>
    public string StorageKind => Kind.ToString().ToLowerInvariant();

    /// <summary>宿主持久化用作用域键（原始层级键，不含类型前缀）。</summary>
    public string StorageKey => Key;

    public static bool TryParseStorage(string? kind, string? key, out BaseScopeRef? scope)
    {
        scope = null;
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(key)) return false;
        if (!Enum.TryParse<BaseScopeKind>(kind!.Trim(), ignoreCase: true, out var parsed)) return false;
        try
        {
            scope = new BaseScopeRef(parsed, key!.Trim());
            return true;
        }
        catch
        {
            scope = null;
            return false;
        }
    }

    public static BaseScopeRef Global() => new(BaseScopeKind.Global, "*");

    public static BaseScopeRef Project(string projectKey) => new(BaseScopeKind.Project, Normalize(projectKey));

    public static BaseScopeRef Module(string projectKey, string moduleKey)
        => new(BaseScopeKind.Module, Normalize(projectKey) + "/" + Normalize(moduleKey));

    public static BaseScopeRef Object(string projectKey, string moduleKey, string objectKey)
        => new(BaseScopeKind.Object, Normalize(projectKey) + "/" + Normalize(moduleKey) + "/" + Normalize(objectKey));

    internal static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("base-scope-key-empty");
        return value.Trim();
    }

    public override string ToString() => CanonicalKey;
}

/// <summary>
/// 请求/查询侧作用域键：识别“哪个项目/模块/物体上执行哪个任务族”。
/// <para>ObjectKey/ModuleKey 为空表示查询停留在上层；TaskFamily 为空或 "*" 表示不限任务族。</para>
/// </summary>
public sealed record BaseScopeKey
{
    public BaseScopeKey(string projectKey, string taskFamily, string? moduleKey = null, string? objectKey = null)
    {
        if (string.IsNullOrWhiteSpace(projectKey)) throw new ArgumentException("base-scope-project-empty", nameof(projectKey));
        if (string.IsNullOrWhiteSpace(taskFamily)) throw new ArgumentException("base-scope-task-family-empty", nameof(taskFamily));
        ProjectKey = projectKey.Trim();
        ModuleKey = string.IsNullOrWhiteSpace(moduleKey) ? null : moduleKey.Trim();
        ObjectKey = string.IsNullOrWhiteSpace(objectKey) ? null : objectKey.Trim();
        TaskFamily = taskFamily.Trim();
        if (ObjectKey is not null && ModuleKey is null)
        {
            throw new ArgumentException("base-scope-object-requires-module", nameof(objectKey));
        }
    }

    public string ProjectKey { get; }

    public string? ModuleKey { get; }

    public string? ObjectKey { get; }

    public string TaskFamily { get; }

    /// <summary>选择该查询键对应的最具体作用域引用。</summary>
    public BaseScopeRef ToScopeRef()
    {
        if (ObjectKey is not null && ModuleKey is not null) return BaseScopeRef.Object(ProjectKey, ModuleKey, ObjectKey);
        if (ModuleKey is not null) return BaseScopeRef.Module(ProjectKey, ModuleKey);
        return BaseScopeRef.Project(ProjectKey);
    }

    /// <summary>按 Global → Project → Module → Object 生成继承链（始终包含 Global 与 Project）。</summary>
    public IReadOnlyList<BaseScopeRef> InheritanceChain()
    {
        var chain = new List<BaseScopeRef>(4) { BaseScopeRef.Global(), BaseScopeRef.Project(ProjectKey) };
        if (ModuleKey is not null) chain.Add(BaseScopeRef.Module(ProjectKey, ModuleKey));
        if (ObjectKey is not null && ModuleKey is not null) chain.Add(BaseScopeRef.Object(ProjectKey, ModuleKey, ObjectKey));
        return chain;
    }

    /// <summary>作用域键是否在本次查询的继承链内。</summary>
    public bool ContainsScope(BaseScopeRef scope)
        => InheritanceChain().Any(s => string.Equals(s.CanonicalKey, scope.CanonicalKey, StringComparison.Ordinal));

    /// <summary>任务族是否匹配（条目未限定任务族时对所有任务族开放）。</summary>
    public bool MatchesTaskFamily(string? entryTaskFamily)
        => string.IsNullOrWhiteSpace(entryTaskFamily)
           || entryTaskFamily == "*"
           || string.Equals(entryTaskFamily, TaskFamily, StringComparison.Ordinal);
}

/// <summary>基础上下文可见性判定（单一规则点；默认拒绝 + 可见性不得越级）。</summary>
public static class BaseScopeVisibility
{
    /// <summary>
    /// 条目是否允许进入本次查询。
    /// <para>Private 仅同源任务可见；其余可见级别要求查询作用域不低于条目可见范围。</para>
    /// </summary>
    public static bool IsVisible(BaseContextVisibility visibility, BaseScopeRef entryScope, string? sourceTaskKey, BaseScopeQuery query)
    {
        if (!Enum.IsDefined(visibility)) return false;
        switch (visibility)
        {
            case BaseContextVisibility.Private:
                return !string.IsNullOrEmpty(sourceTaskKey)
                       && string.Equals(sourceTaskKey, query.TaskKey, StringComparison.Ordinal);
            case BaseContextVisibility.Object:
                return query.Scope.ContainsScope(entryScope) && query.Scope.ObjectKey is not null;
            case BaseContextVisibility.Module:
                return entryScope.Kind == BaseScopeKind.Global
                       || entryScope.Kind == BaseScopeKind.Project
                       || (query.Scope.ModuleKey is not null && query.Scope.ContainsScope(entryScope));
            case BaseContextVisibility.Project:
                return query.Scope.ContainsScope(entryScope) || entryScope.Kind == BaseScopeKind.Global;
            case BaseContextVisibility.Global:
                return true;
            default:
                return false;
        }
    }
}

/// <summary>查询包装：作用域 + 可选任务键（Private 可见性判定使用）。</summary>
public sealed record BaseScopeQuery(BaseScopeKey Scope, string? TaskKey = null);

public static class BaseScopeKeys
{
    public const string GlobalTaskFamily = "*";

    public static BaseContextVisibility DefaultVisibility(BaseScopeKind kind) => kind switch
    {
        BaseScopeKind.Global => BaseContextVisibility.Global,
        BaseScopeKind.Project => BaseContextVisibility.Project,
        BaseScopeKind.Module => BaseContextVisibility.Module,
        BaseScopeKind.Object => BaseContextVisibility.Object,
        _ => BaseContextVisibility.Private,
    };
}
