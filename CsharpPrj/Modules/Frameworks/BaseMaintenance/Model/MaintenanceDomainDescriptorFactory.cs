#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>维护域 descriptor 与重建命令的通用构造入口，避免各域手抄命令模板。</summary>
public static class MaintenanceDomainDescriptorFactory
{
    public static MaintenanceDomainDescriptor Create(
        string domainId,
        string description,
        int order,
        MaintenanceActionKind action,
        string ownership = "unknown",
        bool requiresSnapshot = true,
        int defaultBatchSize = 500,
        string? rebuildCommand = null)
        => new(domainId, description, order, action, ownership, requiresSnapshot, rebuildCommand, defaultBatchSize);

    public static string RunCommand(string domainId)
        => "maintenance action=run domains=" + domainId;

    public static string AssessCommand(string domainId)
        => "maintenance action=assess domains=" + domainId;
}
