#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>维护域健康项：试运行评估结果与失败信息。</summary>
public sealed record MaintenanceDomainHealth(
    string DomainId,
    string Action,
    string Ownership,
    bool RequiresSnapshot,
    bool Ok,
    int Candidates,
    long EstimatedBytes,
    string Summary,
    string? Error)
{
    public IReadOnlyDictionary<string, string>? Metrics { get; init; }
}

/// <summary>维护域健康评估：逐域 DryRun 评估，单域异常不影响其余域。</summary>
public static class MaintenanceHealthEvaluator
{
    public static IReadOnlyList<MaintenanceDomainHealth> Evaluate(
        IEnumerable<IMaintenanceDomain> domains,
        IReadOnlyCollection<string>? domainIds = null,
        Func<string, MaintenanceRetentionPolicy>? policyResolver = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domains);
        var filter = domainIds is { Count: > 0 }
            ? new HashSet<string>(domainIds.Where(static id => !string.IsNullOrWhiteSpace(id)).Select(static id => id.Trim()), StringComparer.Ordinal)
            : null;
        var source = domains
            .OrderBy(static d => d.Descriptor.Order)
            .ThenBy(static d => d.Descriptor.DomainId, StringComparer.Ordinal)
            .ToArray();
        var items = new List<MaintenanceDomainHealth>();
        foreach (var domain in source)
        {
            var descriptor = domain.Descriptor;
            if (filter is not null && !filter.Contains(descriptor.DomainId)) continue;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var assessment = domain.Assess(
                    new MaintenanceAssessmentContext(
                        "health",
                        descriptor.DomainId,
                        DryRun: true,
                        policyResolver?.Invoke(descriptor.DomainId)),
                    cancellationToken);
                if (assessment is null) throw new InvalidOperationException("maintenance-assessment-null");
                assessment.Validate();
                items.Add(new MaintenanceDomainHealth(
                    descriptor.DomainId,
                    descriptor.Action.ToString().ToLowerInvariant(),
                    descriptor.Ownership,
                    descriptor.RequiresSnapshot,
                    Ok: true,
                    assessment.Candidates,
                    assessment.EstimatedBytes,
                    assessment.Summary,
                    Error: null)
                {
                    Metrics = assessment.Metrics,
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                items.Add(new MaintenanceDomainHealth(
                    descriptor.DomainId,
                    descriptor.Action.ToString().ToLowerInvariant(),
                    descriptor.Ownership,
                    descriptor.RequiresSnapshot,
                    Ok: false,
                    0,
                    0,
                    string.Empty,
                    "assess-failed:" + ex.GetType().Name + ":" + ex.Message));
            }
        }
        return items;
    }
}
