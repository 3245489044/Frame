#nullable enable

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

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
    Compact = 8,
    Retire = 9,
}

/// <summary>存储无关的清理保留策略：时间窗口、每键保留数、表白名单与归档要求。</summary>
public sealed record MaintenanceRetentionPolicy
{
    public DateTimeOffset? BeforeUtc { get; init; }
    public int? RetentionDays { get; init; }
    public int? KeepLatestPerKey { get; init; }
    public IReadOnlyList<string>? TableScopes { get; init; }
    public bool ArchiveRequired { get; init; } = true;
    public bool AllowUnarchived { get; init; }
    public IReadOnlyDictionary<string, string>? Options { get; init; }

    public DateTimeOffset? ResolveCutoff(DateTimeOffset now)
    {
        if (BeforeUtc is { } before) return before;
        if (RetentionDays is { } days) return now.AddDays(-days);
        return null;
    }

    public IReadOnlyList<string> ResolveTables(IReadOnlyList<string> defaults)
    {
        if (TableScopes is null || TableScopes.Count == 0) return defaults;
        return TableScopes
            .Where(static t => !string.IsNullOrWhiteSpace(t))
            .Select(static t => t.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static t => t, StringComparer.Ordinal)
            .ToArray();
    }

    public string? GetOption(string key)
        => Options is not null && Options.TryGetValue(key, out var value) ? value : null;

    public void Validate()
    {
        if (RetentionDays is < 0) throw new ArgumentOutOfRangeException(nameof(RetentionDays), "retention days must be >= 0");
        if (KeepLatestPerKey is <= 0) throw new ArgumentOutOfRangeException(nameof(KeepLatestPerKey), "keep latest per key must be > 0");
        if (!ArchiveRequired && !AllowUnarchived)
            throw new InvalidOperationException("maintenance-archive-required: set AllowUnarchived to disable archive for destructive actions");
    }

    public string ComputeDigest()
    {
        var builder = new StringBuilder();
        builder.Append("before=").Append(BeforeUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty).Append('\n');
        builder.Append("days=").Append(RetentionDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('\n');
        builder.Append("keep=").Append(KeepLatestPerKey?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('\n');
        builder.Append("archive=").Append(ArchiveRequired ? "1" : "0").Append('\n');
        builder.Append("allowUnarchived=").Append(AllowUnarchived ? "1" : "0").Append('\n');
        if (TableScopes is not null)
        {
            foreach (var table in TableScopes.Where(static t => !string.IsNullOrWhiteSpace(t))
                         .Select(static t => t.Trim()).Distinct(StringComparer.Ordinal).OrderBy(static t => t, StringComparer.Ordinal))
                builder.Append("table=").Append(table).Append('\n');
        }
        if (Options is not null)
        {
            foreach (var pair in Options.OrderBy(static p => p.Key, StringComparer.Ordinal))
                builder.Append("opt=").Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>归档引用：内容寻址归档文件及其来源批次摘要。</summary>
public sealed record MaintenanceArchiveRef(
    string ArchiveId,
    string RunId,
    string DomainId,
    int BatchNumber,
    string Key,
    string Digest,
    string RelativePath,
    long OriginalBytes,
    long CompressedBytes,
    string ContentType = "application/jsonl")
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ArchiveId)) throw new InvalidOperationException("maintenance-archive-id-empty");
        if (string.IsNullOrWhiteSpace(RunId)) throw new InvalidOperationException("maintenance-archive-run-id-empty");
        if (string.IsNullOrWhiteSpace(DomainId)) throw new InvalidOperationException("maintenance-archive-domain-id-empty");
        if (string.IsNullOrWhiteSpace(Digest)) throw new InvalidOperationException("maintenance-archive-digest-empty");
        if (string.IsNullOrWhiteSpace(RelativePath)) throw new InvalidOperationException("maintenance-archive-path-empty");
        if (OriginalBytes < 0 || CompressedBytes < 0) throw new InvalidOperationException("maintenance-archive-bytes-negative");
    }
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

public sealed record MaintenanceAssessment(
    int Candidates,
    long EstimatedBytes,
    string Summary = "",
    IReadOnlyDictionary<string, string>? Metrics = null)
{
    public static MaintenanceAssessment Empty(string summary = "") => new(0, 0, summary);

    public void Validate()
    {
        if (Candidates < 0) throw new InvalidOperationException("maintenance-assessment-candidates-negative");
        if (EstimatedBytes < 0) throw new InvalidOperationException("maintenance-assessment-bytes-negative");
    }
}

public sealed record MaintenanceAssessmentContext(
    string RunId,
    string DomainId,
    bool DryRun,
    MaintenanceRetentionPolicy? Policy = null)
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
    bool DryRun,
    MaintenanceRetentionPolicy? Policy = null)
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
    public IReadOnlyList<MaintenanceArchiveRef>? Archives { get; init; }

    /// <summary>本批扫描但未处理（谓词未命中/在途/依赖失败等）的条目数。</summary>
    public int Skipped { get; init; }

    /// <summary>域自定义的上报指标（跳过原因计数等）；不得含正文/密钥。</summary>
    public IReadOnlyDictionary<string, string>? Metrics { get; init; }

    public static MaintenanceBatchResult Done(int processed = 0, int changed = 0, long bytesReclaimed = 0, string? note = null)
        => new(processed, changed, bytesReclaimed, false, null, note);

    public void Validate()
    {
        if (Processed < 0) throw new InvalidOperationException("maintenance-batch-processed-negative");
        if (Changed < 0) throw new InvalidOperationException("maintenance-batch-changed-negative");
        if (BytesReclaimed < 0) throw new InvalidOperationException("maintenance-batch-bytes-negative");
        if (Skipped < 0) throw new InvalidOperationException("maintenance-batch-skipped-negative");
        if (HasMore && string.IsNullOrWhiteSpace(NextCursor))
            throw new InvalidOperationException("maintenance-batch-missing-next-cursor");
        if (Archives is not null)
        {
            foreach (var reference in Archives)
            {
                if (reference is null) throw new InvalidOperationException("maintenance-batch-archive-null");
                reference.Validate();
            }
        }
    }
}

public sealed record MaintenanceVerificationContext(
    string RunId,
    string DomainId,
    MaintenanceRetentionPolicy? Policy = null)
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
    public IReadOnlyList<MaintenanceArchiveRef> Archives { get; init; } = Array.Empty<MaintenanceArchiveRef>();

    public int Skipped { get; init; }

    public IReadOnlyDictionary<string, string>? Metrics { get; init; }

    public long ArchiveBytesWritten => Archives.Sum(static a => a.CompressedBytes);

    public long NetBytesReclaimed => Math.Max(0, BytesReclaimed - ArchiveBytesWritten);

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
            atUtc)
        {
            Archives = result.Archives ?? Array.Empty<MaintenanceArchiveRef>(),
            Skipped = result.Skipped,
            Metrics = result.Metrics,
        };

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
    public int Skipped => Batches.Where(static b => b.Succeeded).Sum(static b => b.Skipped);
    public long BytesReclaimed => Batches.Where(static b => b.Succeeded).Sum(static b => b.BytesReclaimed);
    public long ArchiveBytesWritten => Batches.Sum(static b => b.ArchiveBytesWritten);
    public long NetBytesReclaimed => Math.Max(0, BytesReclaimed - ArchiveBytesWritten);
}

public sealed record MaintenanceRunReport
{
    public required string RunId { get; init; }
    public MaintenanceRunStatus Status { get; init; }
    public bool DryRun { get; init; }
    public string? SnapshotId { get; init; }
    public bool SnapshotDiscarded { get; init; }
    public string? PolicyDigest { get; init; }
    public string? PolicyProfile { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public IReadOnlyList<MaintenanceDomainReport> Domains { get; init; } = Array.Empty<MaintenanceDomainReport>();

    public int Processed => Domains.Sum(static d => d.Processed);
    public int Changed => Domains.Sum(static d => d.Changed);
    public int Skipped => Domains.Sum(static d => d.Skipped);
    public long BytesReclaimed => Domains.Sum(static d => d.BytesReclaimed);
    public long ArchiveBytesWritten => Domains.Sum(static d => d.ArchiveBytesWritten);
    public long NetBytesReclaimed => Math.Max(0, BytesReclaimed - ArchiveBytesWritten);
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
    public MaintenanceRetentionPolicy? Policy { get; init; }

    /// <summary>按域覆盖的保留策略；未声明的域回落到 <see cref="Policy"/>。</summary>
    public IReadOnlyDictionary<string, MaintenanceRetentionPolicy>? DomainPolicies { get; init; }

    /// <summary>策略 profile 名（可审计元数据；不参与策略判定）。</summary>
    public string? PolicyProfile { get; init; }

    public bool DiscardSnapshotOnSuccess { get; init; }

    public MaintenanceRetentionPolicy ResolvePolicy(string domainId)
    {
        var fallback = Policy ?? new MaintenanceRetentionPolicy();
        if (DomainPolicies is null || string.IsNullOrWhiteSpace(domainId)) return fallback;
        return DomainPolicies.TryGetValue(domainId, out var overridePolicy) && overridePolicy is not null
            ? overridePolicy
            : fallback;
    }

    /// <summary>全局策略与全部按域覆盖的有效摘要；续跑必须一致。</summary>
    public string ComputePolicyDigest()
    {
        var global = Policy ?? new MaintenanceRetentionPolicy();
        var globalDigest = global.ComputeDigest();
        if (DomainPolicies is null || DomainPolicies.Count == 0) return globalDigest;
        var builder = new StringBuilder();
        builder.Append("global=").Append(globalDigest).Append('\n');
        foreach (var pair in DomainPolicies
                     .Where(static p => !string.IsNullOrWhiteSpace(p.Key) && p.Value is not null)
                     .OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            builder.Append("domain=").Append(pair.Key.Trim()).Append('=').Append(pair.Value!.ComputeDigest()).Append('\n');
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Validate()
    {
        if (BatchSize is <= 0) throw new ArgumentOutOfRangeException(nameof(BatchSize), "batch size must be > 0");
        if (MaxBatchesPerDomain <= 0) throw new ArgumentOutOfRangeException(nameof(MaxBatchesPerDomain), "max batches must be > 0");
        if (Resume && string.IsNullOrWhiteSpace(RunId))
            throw new ArgumentException("maintenance-resume-requires-run-id");
        Policy?.Validate();
        if (DomainPolicies is not null)
        {
            foreach (var pair in DomainPolicies)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ArgumentException("maintenance-domain-policy-key-empty");
                if (pair.Value is null)
                    throw new ArgumentException("maintenance-domain-policy-null:" + pair.Key);
                pair.Value.Validate();
            }
        }
    }
}
