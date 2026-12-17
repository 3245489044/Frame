#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>维护域的主要动作类型；存储规则由域插件实现。</summary>
public enum MaintenanceActionKind
{
    Rewrite = 1,
    Rebuild = 2,
    ArchiveSnapshot = 3,
    Collect = 4,
    Vacuum = 5,
    Bootstrap = 6,
    NeedsReview = 7,
}

public enum MaintenanceRunStatus
{
    Running = 0,
    Succeeded = 1,
    Failed = 2,
    Canceled = 3,
}

public enum MaintenanceDomainStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Skipped = 4,
    Canceled = 5,
}

/// <summary>维护域描述：声明顺序、动作、快照需求与数据所有权。</summary>
public sealed record MaintenanceDomainDescriptor(
    string DomainId,
    string Description,
    int Order,
    MaintenanceActionKind Action,
    string Ownership = "unknown",
    bool RequiresSnapshot = true,
    string? RebuildCommand = null,
    int DefaultBatchSize = 500)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DomainId)) throw new ArgumentException("maintenance-domain-id-empty");
        if (string.IsNullOrWhiteSpace(Description)) throw new ArgumentException("maintenance-domain-description-empty:" + DomainId);
        if (string.IsNullOrWhiteSpace(Ownership)) throw new ArgumentException("maintenance-domain-ownership-empty:" + DomainId);
        if (DefaultBatchSize <= 0) throw new ArgumentOutOfRangeException(nameof(DefaultBatchSize), "batch size must be > 0");
        if (Action == MaintenanceActionKind.NeedsReview) throw new ArgumentException("maintenance-domain-needs-review-invalid:" + DomainId);
    }
}

public sealed record MaintenanceAssessment(int Candidates, long EstimatedBytes, string Summary = "")
{
    public static MaintenanceAssessment Empty(string summary = "") => new(0, 0, summary);

    public void Validate()
    {
        if (Candidates < 0) throw new InvalidOperationException("maintenance-assessment-candidates-negative");
        if (EstimatedBytes < 0) throw new InvalidOperationException("maintenance-assessment-bytes-negative");
    }
}

public sealed record MaintenanceAssessmentContext(string RunId, string DomainId, bool DryRun)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RunId)) throw new ArgumentException("maintenance-run-id-empty");
        if (string.IsNullOrWhiteSpace(DomainId)) throw new ArgumentException("maintenance-domain-id-empty");
    }
}

public sealed record MaintenanceBatchContext(
    string RunId,
    string DomainId,
    int BatchNumber,
    int BatchSize,
    string? Cursor,
    bool DryRun)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RunId)) throw new ArgumentException("maintenance-run-id-empty");
        if (string.IsNullOrWhiteSpace(DomainId)) throw new ArgumentException("maintenance-domain-id-empty");
        if (BatchNumber <= 0) throw new ArgumentOutOfRangeException(nameof(BatchNumber));
        if (BatchSize <= 0) throw new ArgumentOutOfRangeException(nameof(BatchSize));
    }
}

public sealed record MaintenanceBatchResult(
    int Processed,
    int Changed,
    long BytesReclaimed,
    bool HasMore,
    string? NextCursor = null,
    string? Note = null)
{
    public static MaintenanceBatchResult Done(int processed = 0, int changed = 0, long bytesReclaimed = 0, string? note = null)
        => new(processed, changed, bytesReclaimed, false, null, note);

    public void Validate()
    {
        if (Processed < 0) throw new InvalidOperationException("maintenance-batch-processed-negative");
        if (Changed < 0) throw new InvalidOperationException("maintenance-batch-changed-negative");
        if (BytesReclaimed < 0) throw new InvalidOperationException("maintenance-batch-bytes-negative");
        if (HasMore && string.IsNullOrWhiteSpace(NextCursor))
            throw new InvalidOperationException("maintenance-batch-missing-next-cursor");
    }
}

public sealed record MaintenanceVerificationContext(string RunId, string DomainId)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RunId)) throw new ArgumentException("maintenance-run-id-empty");
        if (string.IsNullOrWhiteSpace(DomainId)) throw new ArgumentException("maintenance-domain-id-empty");
    }
}

public sealed record MaintenanceVerificationResult(bool Passed, IReadOnlyList<string> Failures)
{
    public static MaintenanceVerificationResult Ok() => new(true, Array.Empty<string>());

    public static MaintenanceVerificationResult Fail(params string[] failures)
    {
        var list = failures is { Length: > 0 }
            ? failures.Where(static f => !string.IsNullOrWhiteSpace(f)).ToArray()
            : new[] { "maintenance-verification-failed" };
        return new MaintenanceVerificationResult(false, list);
    }

    public void Validate()
    {
        if (!Passed && (Failures is null || Failures.Count == 0))
            throw new InvalidOperationException("maintenance-verification-failures-empty");
    }
}

public sealed record MaintenanceBatchOutcome(
    string RunId,
    string DomainId,
    int BatchNumber,
    bool Succeeded,
    bool DryRun,
    int Processed,
    int Changed,
    long BytesReclaimed,
    bool HasMore,
    string? Cursor,
    string? Note,
    string? Error,
    DateTimeOffset AtUtc)
{
    public static MaintenanceBatchOutcome Success(
        string runId,
        string domainId,
        int batchNumber,
        bool dryRun,
        MaintenanceBatchResult result,
        DateTimeOffset atUtc)
        => new(
            runId,
            domainId,
            batchNumber,
            Succeeded: true,
            dryRun,
            result.Processed,
            result.Changed,
            result.BytesReclaimed,
            result.HasMore,
            result.NextCursor,
            result.Note,
            Error: null,
            atUtc);

    public static MaintenanceBatchOutcome Failure(
        string runId,
        string domainId,
        int batchNumber,
        bool dryRun,
        string? cursor,
        string error,
        DateTimeOffset atUtc)
        => new(
            runId,
            domainId,
            batchNumber,
            Succeeded: false,
            dryRun,
            0,
            0,
            0,
            HasMore: false,
            cursor,
            Note: null,
            string.IsNullOrWhiteSpace(error) ? "maintenance-batch-failed" : error,
            atUtc);
}

/// <summary>单个域的可续跑进度；BatchesComplete 表示批次游标已走完，可能尚待验证。</summary>
public sealed record MaintenanceDomainProgress
{
    public required string RunId { get; init; }
    public required string DomainId { get; init; }
    public MaintenanceDomainStatus Status { get; init; } = MaintenanceDomainStatus.Pending;
    public string? Cursor { get; init; }
    public bool BatchesComplete { get; init; }
    public int BatchCount { get; init; }
    public int Processed { get; init; }
    public int Changed { get; init; }
    public long BytesReclaimed { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

public sealed record MaintenanceSnapshot(
    string SnapshotId,
    string RunId,
    string Label,
    DateTimeOffset CreatedAtUtc);

public sealed record MaintenanceDomainReport
{
    public required string DomainId { get; init; }
    public MaintenanceDomainStatus Status { get; init; }
    public MaintenanceAssessment? Assessment { get; init; }
    public IReadOnlyList<MaintenanceBatchOutcome> Batches { get; init; } = Array.Empty<MaintenanceBatchOutcome>();
    public MaintenanceVerificationResult? Verification { get; init; }
    public string? Error { get; init; }

    public int Processed => Batches.Where(static b => b.Succeeded).Sum(static b => b.Processed);
    public int Changed => Batches.Where(static b => b.Succeeded).Sum(static b => b.Changed);
    public long BytesReclaimed => Batches.Where(static b => b.Succeeded).Sum(static b => b.BytesReclaimed);
}

public sealed record MaintenanceRunReport
{
    public required string RunId { get; init; }
    public MaintenanceRunStatus Status { get; init; }
    public bool DryRun { get; init; }
    public string? SnapshotId { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public IReadOnlyList<MaintenanceDomainReport> Domains { get; init; } = Array.Empty<MaintenanceDomainReport>();

    public int Processed => Domains.Sum(static d => d.Processed);
    public int Changed => Domains.Sum(static d => d.Changed);
    public long BytesReclaimed => Domains.Sum(static d => d.BytesReclaimed);
    public bool HasFailures => Domains.Any(static d => d.Status == MaintenanceDomainStatus.Failed);

    public IReadOnlyList<string> Failures
        => Domains
            .Where(static d => d.Status == MaintenanceDomainStatus.Failed)
            .Select(static d => string.IsNullOrWhiteSpace(d.Error) ? d.DomainId + ":failed" : d.DomainId + ":" + d.Error)
            .ToArray();
}

public sealed record MaintenanceRunOptions
{
    public string? RunId { get; init; }
    public IReadOnlyList<string>? DomainIds { get; init; }
    public bool DryRun { get; init; }
    public int? BatchSize { get; init; }
    public int MaxBatchesPerDomain { get; init; } = 100_000;
    public bool Resume { get; init; }
    public bool RestoreSnapshotOnFailure { get; init; }
    public string? SnapshotLabel { get; init; }

    public void Validate()
    {
        if (BatchSize is <= 0) throw new ArgumentOutOfRangeException(nameof(BatchSize), "batch size must be > 0");
        if (MaxBatchesPerDomain <= 0) throw new ArgumentOutOfRangeException(nameof(MaxBatchesPerDomain), "max batches must be > 0");
        if (Resume && string.IsNullOrWhiteSpace(RunId))
            throw new ArgumentException("maintenance-resume-requires-run-id");
    }
}
