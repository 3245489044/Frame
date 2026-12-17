namespace Modules.Frameworks.BaseContextKernel;

public enum BaseTaskStatus
{
    Draft = 0,
    Active = 1,
    Archived = 2,
}

/// <summary>基础任务使用统计（由投影/蒸馏更新，供配方选择与降权参考）。</summary>
public sealed record BaseTaskStats
{
    public static BaseTaskStats Empty { get; } = new();

    public int UseCount { get; init; }
    public int SuccessCount { get; init; }
    public int PartialCount { get; init; }
    public int FailureCount { get; init; }
    public double AverageSteps { get; init; }
    public DateTimeOffset? LastUsedAtUtc { get; init; }

    public double SuccessRate => UseCount <= 0 ? 0 : (double)SuccessCount / UseCount;

    public BaseTaskStats WithRun(RunStatus status, double steps = 0)
    {
        var success = status == RunStatus.Succeeded ? SuccessCount + 1 : SuccessCount;
        var partial = status == RunStatus.Partial ? PartialCount + 1 : PartialCount;
        var failure = status is RunStatus.Failed or RunStatus.Canceled ? FailureCount + 1 : FailureCount;
        var count = UseCount + 1;
        var avg = count <= 0 ? 0 : (AverageSteps * UseCount + steps) / count;
        return this with
        {
            UseCount = count,
            SuccessCount = success,
            PartialCount = partial,
            FailureCount = failure,
            AverageSteps = avg,
            LastUsedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    public void Validate()
    {
        if (UseCount < 0 || SuccessCount < 0 || PartialCount < 0 || FailureCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(UseCount), "base-task-stats-negative");
        }

        if (AverageSteps < 0) throw new ArgumentOutOfRangeException(nameof(AverageSteps));
        if (SuccessCount + PartialCount + FailureCount > UseCount)
        {
            throw new ArgumentException("base-task-stats-outcome-exceeds-use");
        }
    }
}

/// <summary>
/// 基础任务定义（可复用配方，不是执行实例）：通用步骤/预算/验证与业务模板/清单分离存放。
/// <para>每次具体运行从本配方派生 ur_tasks 实例，并记录 baseTaskId + version + 执行 delta。</para>
/// </summary>
public sealed record BaseTaskDefinition
{
    public required string BaseTaskId { get; init; }
    public required string TaskFamily { get; init; }
    public required BaseScopeRef Scope { get; init; }
    public int Version { get; init; } = 1;
    public BaseTaskStatus Status { get; init; } = BaseTaskStatus.Active;

    /// <summary>通用逻辑：步骤骨架、工具清单/预算、上下文装载策略、输出契约、蒸馏规则。</summary>
    public required string GenericRecipeJson { get; init; }

    /// <summary>业务逻辑：业务模板/清单/对象选择器/领域校验器 id；由业务模块注册维护。</summary>
    public string BusinessRecipeJson { get; init; } = "{}";

    public string InputSchemaJson { get; init; } = "{}";
    public string OutputSchemaJson { get; init; } = "{}";
    public string VerificationJson { get; init; } = "{}";
    public BaseTaskStats Stats { get; init; } = BaseTaskStats.Empty;
    public IReadOnlyList<string> CreatedFromRunIds { get; init; } = Array.Empty<string>();
    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(BaseTaskId)) throw new ArgumentException("base-task-id-empty");
        if (string.IsNullOrWhiteSpace(TaskFamily)) throw new ArgumentException("base-task-family-empty:" + BaseTaskId);
        if (Scope is null) throw new ArgumentException("base-task-scope-null:" + BaseTaskId);
        if (Version <= 0) throw new ArgumentOutOfRangeException(nameof(Version), "base-task-version-must-be-positive");
        if (string.IsNullOrWhiteSpace(GenericRecipeJson)) throw new ArgumentException("base-task-generic-recipe-empty:" + BaseTaskId);
        Stats.Validate();
    }
}

/// <summary>基础任务解析结果：命中 active 配方或回退到通用空配方。</summary>
public sealed record BaseTaskSelection
{
    public required BaseTaskDefinition Task { get; init; }
    public bool IsFallback { get; init; }
    public string? Reason { get; init; }
}

/// <summary>根据任务族/作用域选择基础任务：精确作用域优先（Object > Module > Project > Global），同作用域取最高 active 版本。</summary>
public static class BaseTaskSelector
{
    public static BaseTaskSelection Select(IEnumerable<BaseTaskDefinition> tasks, BaseScopeKey query)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(query);
        var chain = query.InheritanceChain();
        var rank = chain
            .Select((s, i) => new { s.CanonicalKey, Rank = i })
            .ToDictionary(x => x.CanonicalKey, x => x.Rank, StringComparer.Ordinal);

        var candidates = tasks
            .Where(t => t.Status == BaseTaskStatus.Active)
            .Where(t => string.Equals(t.TaskFamily, query.TaskFamily, StringComparison.Ordinal))
            .Where(t => rank.ContainsKey(t.Scope.CanonicalKey))
            .OrderByDescending(t => rank[t.Scope.CanonicalKey])
            .ThenByDescending(t => t.Version)
            .ThenBy(t => t.BaseTaskId, StringComparer.Ordinal)
            .ToArray();

        if (candidates.Length > 0)
        {
            return new BaseTaskSelection { Task = candidates[0], IsFallback = false };
        }

        var fallback = new BaseTaskDefinition
        {
            BaseTaskId = "generic:" + query.TaskFamily,
            TaskFamily = query.TaskFamily,
            Scope = BaseScopeRef.Global(),
            Version = 0,
            Status = BaseTaskStatus.Active,
            GenericRecipeJson = "{}",
        };
        return new BaseTaskSelection { Task = fallback, IsFallback = true, Reason = "no-active-base-task" };
    }
}

/// <summary>基础任务版本演进：接收运行结果统计与新配方，生成新版本（保留旧版本号与来源）。</summary>
public static class BaseTaskEvolution
{
    public static BaseTaskDefinition Evolve(
        BaseTaskDefinition current,
        RunStatus outcome,
        double steps,
        string? newGenericRecipeJson = null,
        string? newBusinessRecipeJson = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        current.Validate();
        var changedRecipe = newGenericRecipeJson is not null || newBusinessRecipeJson is not null;
        var next = current with
        {
            Version = changedRecipe ? current.Version + 1 : current.Version,
            GenericRecipeJson = newGenericRecipeJson ?? current.GenericRecipeJson,
            BusinessRecipeJson = newBusinessRecipeJson ?? current.BusinessRecipeJson,
            Stats = current.Stats.WithRun(outcome, steps),
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        next.Validate();
        return next;
    }
}
