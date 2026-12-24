namespace Modules.Frameworks.BaseContextKernel;

public sealed class DelegateProjection : IProjection
{
    private readonly Func<ProjectionContext, ProjectionResult> _apply;

    public DelegateProjection(string name, int version, Func<ProjectionContext, ProjectionResult> apply)
    {
        Name = name;
        Version = version;
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
    }

    public string Name { get; }
    public int Version { get; }

    public ProjectionResult Apply(ProjectionContext context, CancellationToken cancellationToken = default)
        => _apply(context);
}

/// <summary>单投影运行器：注册委托投影并执行，失败可选按统一格式抛出。</summary>
public static class ProjectionRunner
{
    public static ProjectionRunReport RunSingle(
        IProjectionStateStore? stateStore,
        string projectionName,
        int version,
        ProjectionContext context,
        Func<ProjectionContext, ProjectionResult> apply,
        string? failurePrefix = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(apply);
        var kernel = new ProjectionKernel(stateStore)
            .Register(new DelegateProjection(projectionName, version, apply));
        var report = kernel.Run(context, cancellationToken);
        if (!string.IsNullOrEmpty(failurePrefix) && report.HasFailures)
        {
            throw new InvalidOperationException(failurePrefix + string.Join("; ",
                report.Failures.Select(f => f.ProjectionName + ":" + f.Error)));
        }
        return report;
    }
}
