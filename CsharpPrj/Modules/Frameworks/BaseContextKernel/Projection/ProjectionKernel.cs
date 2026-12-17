namespace Modules.Frameworks.BaseContextKernel;

/// <summary>投影上下文：标识任务/运行与本次重放水位；投影器只依赖本上下文与自身端口。</summary>
public sealed record ProjectionContext
{
    public required string TaskKey { get; init; }
    public string RunId { get; init; } = string.Empty;
    public long Watermark { get; init; }
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TaskKey)) throw new ArgumentException("projection-task-key-empty");
        if (Watermark < 0) throw new ArgumentOutOfRangeException(nameof(Watermark));
    }
}

public enum ProjectionRunStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
    Skipped = 3,
}

/// <summary>单投影执行状态账（持久化后支持重试、水位与失败可见）。</summary>
public sealed record ProjectionState
{
    public required string TaskKey { get; init; }
    public required string ProjectionName { get; init; }
    public int ProjectionVersion { get; init; } = 1;
    public ProjectionRunStatus Status { get; init; } = ProjectionRunStatus.Pending;
    public long LastSeq { get; init; }
    public string? LastError { get; init; }
    public int Attempts { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; init; }
}

/// <summary>投影结果：失败必须带非空错误码；不允许用“空结果”表示失败。</summary>
public sealed record ProjectionResult
{
    private ProjectionResult(bool succeeded, long lastSeq, int changes, string? error)
    {
        Succeeded = succeeded;
        LastSeq = lastSeq;
        Changes = changes;
        Error = error;
    }

    public bool Succeeded { get; }
    public long LastSeq { get; }
    public int Changes { get; }
    public string? Error { get; }

    public static ProjectionResult Success(long lastSeq, int changes = 0) => new(true, lastSeq, changes, null);

    public static ProjectionResult Failure(string error) => new(false, 0, 0, string.IsNullOrWhiteSpace(error) ? "projection-failed" : error);
}

/// <summary>单投影契约：实现必须幂等，允许重放/重试；失败通过 Result 或异常上报，由内核统一落账。</summary>
public interface IProjection
{
    string Name { get; }
    int Version { get; }
    ProjectionResult Apply(ProjectionContext context, CancellationToken cancellationToken = default);
}

/// <summary>投影状态存储端口；宿主用 SQLite 实现，测试用内存实现。</summary>
public interface IProjectionStateStore
{
    ProjectionState? Get(string taskKey, string projectionName);

    void Save(ProjectionState state);
}

public sealed class InMemoryProjectionStateStore : IProjectionStateStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ProjectionState> _states = new(StringComparer.Ordinal);

    public ProjectionState? Get(string taskKey, string projectionName)
    {
        lock (_gate)
        {
            return _states.TryGetValue(Key(taskKey, projectionName), out var state) ? state : null;
        }
    }

    public void Save(ProjectionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate) _states[Key(state.TaskKey, state.ProjectionName)] = state;
    }

    private static string Key(string taskKey, string projectionName) => taskKey + "\u001f" + projectionName;
}

public sealed record ProjectionStepOutcome(
    string ProjectionName,
    int Version,
    ProjectionRunStatus Status,
    long LastSeq,
    int Changes,
    int Attempts,
    string? Error);

/// <summary>一次投影运行报告：即使部分投影失败，其余投影仍会执行；失败明列在 Failures 中。</summary>
public sealed record ProjectionRunReport(
    string TaskKey,
    string RunId,
    long Watermark,
    IReadOnlyList<ProjectionStepOutcome> Outcomes)
{
    public bool HasFailures => Outcomes.Any(o => o.Status == ProjectionRunStatus.Failed);

    public IReadOnlyList<ProjectionStepOutcome> Failures
        => Outcomes.Where(o => o.Status == ProjectionRunStatus.Failed).ToArray();

    public IReadOnlyList<ProjectionStepOutcome> Succeeded
        => Outcomes.Where(o => o.Status == ProjectionRunStatus.Succeeded).ToArray();
}

/// <summary>
/// 投影内核：按注册顺序逐个执行投影；每个投影独立失败边界，异常/失败结果写入状态账并进入报告。
/// <para>核心不变量：永不吞错；一个投影失败不得跳过后续投影；重试不丢失已成功状态。</para>
/// </summary>
public sealed class ProjectionKernel
{
    private readonly List<IProjection> _projections = new();
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly IProjectionStateStore _states;
    private readonly Action<ProjectionStepOutcome>? _onOutcome;

    public ProjectionKernel(IProjectionStateStore? stateStore = null, Action<ProjectionStepOutcome>? onOutcome = null)
    {
        _states = stateStore ?? new InMemoryProjectionStateStore();
        _onOutcome = onOutcome;
    }

    public IReadOnlyList<IProjection> Projections => _projections;

    public ProjectionKernel Register(IProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (string.IsNullOrWhiteSpace(projection.Name)) throw new ArgumentException("projection-name-empty", nameof(projection));
        if (projection.Version <= 0) throw new ArgumentOutOfRangeException(nameof(projection), "projection version must be > 0");
        if (!_names.Add(projection.Name))
        {
            throw new InvalidOperationException("projection-name-duplicate:" + projection.Name);
        }

        _projections.Add(projection);
        return this;
    }

    public ProjectionRunReport Run(ProjectionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Validate();
        var outcomes = new List<ProjectionStepOutcome>(_projections.Count);

        foreach (var projection in _projections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var previous = _states.Get(context.TaskKey, projection.Name);
            var attempts = (previous?.Attempts ?? 0) + 1;
            ProjectionStepOutcome outcome;
            try
            {
                var result = projection.Apply(context, cancellationToken);
                if (result is null)
                {
                    outcome = Failed(projection, attempts, "projection-result-null");
                }
                else if (!result.Succeeded)
                {
                    outcome = Failed(projection, attempts, result.Error ?? "projection-failed");
                }
                else
                {
                    var lastSeq = Math.Max(context.Watermark, result.LastSeq);
                    outcome = new ProjectionStepOutcome(
                        projection.Name,
                        projection.Version,
                        ProjectionRunStatus.Succeeded,
                        lastSeq,
                        result.Changes,
                        attempts,
                        null);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                outcome = Failed(projection, attempts, "exception:" + ex.GetType().Name + ":" + ex.Message);
            }

            _states.Save(new ProjectionState
            {
                TaskKey = context.TaskKey,
                ProjectionName = projection.Name,
                ProjectionVersion = projection.Version,
                Status = outcome.Status,
                LastSeq = outcome.LastSeq,
                LastError = outcome.Error,
                Attempts = outcome.Attempts,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            });
            outcomes.Add(outcome);
            _onOutcome?.Invoke(outcome);
        }

        return new ProjectionRunReport(context.TaskKey, context.RunId, context.Watermark, outcomes);
    }

    private static ProjectionStepOutcome Failed(IProjection projection, int attempts, string error)
        => new(projection.Name, projection.Version, ProjectionRunStatus.Failed, 0, 0, attempts, error);
}
