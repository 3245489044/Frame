#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>
/// 维护域插件端口：按集合/批次处理一类数据，不要求逐行对象。
/// <para>实现负责自身的存储读写；DryRun=true 时必须不产生任何变更。</para>
/// </summary>
public interface IMaintenanceDomain
{
    MaintenanceDomainDescriptor Descriptor { get; }

    MaintenanceAssessment Assess(MaintenanceAssessmentContext context, CancellationToken cancellationToken = default);

    MaintenanceBatchResult ExecuteBatch(MaintenanceBatchContext context, CancellationToken cancellationToken = default);

    MaintenanceVerificationResult Verify(MaintenanceVerificationContext context, CancellationToken cancellationToken = default);
}

/// <summary>维护账本端口：持久化运行报告、域进度与批次结果，用于审计和续跑。</summary>
public interface IMaintenanceStore
{
    void SaveRun(MaintenanceRunReport report);

    MaintenanceRunReport? GetRun(string runId);

    void SaveDomainProgress(MaintenanceDomainProgress progress);

    MaintenanceDomainProgress? GetDomainProgress(string runId, string domainId);

    void SaveBatch(MaintenanceBatchOutcome batch);

    IReadOnlyList<MaintenanceBatchOutcome> ListBatches(string runId, string? domainId = null);
}

/// <summary>一致性快照端口：维护窗口开始时创建，失败时恢复；真实实现由宿主对接 SQLite/文件快照。</summary>
public interface IMaintenanceSnapshotStore
{
    MaintenanceSnapshot Create(string runId, string label, CancellationToken cancellationToken = default);

    void Restore(string snapshotId, CancellationToken cancellationToken = default);

    void Discard(string snapshotId);
}

/// <summary>维护锁端口：TryAcquire 返回 null 表示已有维护运行占用存储。</summary>
public interface IMaintenanceLock
{
    IDisposable? TryAcquire(string runId);
}

/// <summary>写入围栏端口：确保维护窗口内无活跃业务写入；与维护锁互斥不同。</summary>
public interface IMaintenanceWriterFence
{
    IDisposable? TryAcquire(string runId);
}

/// <summary>内容寻址归档端口：归档写、摘要校验、回取与查询；写入需幂等。</summary>
public interface IMaintenanceArchiveStore
{
    MaintenanceArchiveRef Write(
        string runId,
        string domainId,
        int batchNumber,
        string key,
        byte[] payload,
        string contentType = "application/jsonl");

    bool Verify(MaintenanceArchiveRef reference);

    byte[]? Read(MaintenanceArchiveRef reference);

    IReadOnlyList<MaintenanceArchiveRef> List(string? runId = null, string? domainId = null);
}

public interface IMaintenanceClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemMaintenanceClock : IMaintenanceClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
