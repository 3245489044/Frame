#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>
/// 归档式批维护域模板：统一 Validate / 游标批 / DryRun / archive.Write+Verify 与结果组装。
/// 子类只提供源可用性探测、读取批次、归档载荷、落库应用与总量校验钩子；存储访问全部由宿主实现。
/// </summary>
public abstract class ArchivedBatchMaintenanceDomain<TRow, TKey> : IMaintenanceDomain
    where TKey : notnull
{
    private readonly MaintenanceDomainDescriptor _descriptor;
    private readonly string _controlPlaneDbPath;
    private readonly string _databasePath;
    private readonly IMaintenanceArchiveStore _archive;

    protected ArchivedBatchMaintenanceDomain(
        MaintenanceDomainDescriptor descriptor,
        string controlPlaneDbPath,
        IMaintenanceArchiveStore archiveStore,
        string? databasePath = null)
    {
        if (string.IsNullOrWhiteSpace(controlPlaneDbPath))
            throw new ArgumentException("invalid_request", nameof(controlPlaneDbPath));
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _controlPlaneDbPath = controlPlaneDbPath;
        _databasePath = string.IsNullOrWhiteSpace(databasePath) ? controlPlaneDbPath : databasePath!;
        _archive = archiveStore ?? throw new ArgumentNullException(nameof(archiveStore));
    }

    protected string ControlPlaneDbPath => _controlPlaneDbPath;
    protected string DatabasePath => _databasePath;
    protected IMaintenanceArchiveStore ArchiveStore => _archive;
    protected virtual bool SourceAvailable => true;
    protected virtual bool IsEnabled(MaintenanceRetentionPolicy? policy) => true;
    protected bool DatabaseExists => SourceAvailable;

    public MaintenanceDomainDescriptor Descriptor => _descriptor;

    public MaintenanceAssessment Assess(MaintenanceAssessmentContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        if (!IsEnabled(context.Policy)) return MaintenanceAssessment.Empty("disabled by policy");
        if (!DatabaseExists) return MaintenanceAssessment.Empty("controlplane missing");
        return AssessCore(context, cancellationToken);
    }

    public MaintenanceBatchResult ExecuteBatch(MaintenanceBatchContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEnabled(context.Policy)) return MaintenanceBatchResult.Done();
        if (!DatabaseExists) return MaintenanceBatchResult.Done();
        var rows = ReadBatch(context, context.Cursor, context.BatchSize + 1, cancellationToken);
        if (rows.Count == 0) return MaintenanceBatchResult.Done();
        var hasMore = rows.Count > context.BatchSize;
        var selected = rows.Take(context.BatchSize).ToList();
        var nextCursor = hasMore ? FormatCursor(KeyOf(selected[^1])) : null;
        if (context.DryRun)
        {
            return new MaintenanceBatchResult(
                selected.Count,
                0,
                0,
                hasMore,
                nextCursor,
                BuildDryRunNote(context, selected))
            {
                Skipped = SkippedCount(context, selected),
                Metrics = BuildMetrics(context, selected, changed: 0),
            };
        }

        var payload = BuildArchivePayload(context, selected);
        if (payload is null)
        {
            return new MaintenanceBatchResult(
                selected.Count,
                0,
                0,
                hasMore,
                nextCursor,
                "archive-payload-empty;skipped=" + selected.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ";domain=" + Descriptor.DomainId)
            {
                Skipped = SkippedCount(context, selected),
                Metrics = BuildMetrics(context, selected, changed: 0),
            };
        }
        var archive = _archive.Write(
            context.RunId,
            Descriptor.DomainId,
            context.BatchNumber,
            BuildArchiveKey(context, selected),
            System.Text.Encoding.UTF8.GetBytes(payload),
            "application/jsonl");
        if (!_archive.Verify(archive))
            throw new InvalidOperationException("archive-verify-failed:" + archive.ArchiveId);

        var (changed, reclaimed) = ApplyBatch(context, selected, archive, cancellationToken);
        return new MaintenanceBatchResult(
            selected.Count,
            changed,
            reclaimed,
            hasMore,
            nextCursor,
            BuildAppliedNote(context, changed))
        {
            Archives = new[] { archive },
            Skipped = SkippedCount(context, selected),
            Metrics = BuildMetrics(context, selected, changed),
        };
    }

    public MaintenanceVerificationResult Verify(MaintenanceVerificationContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        if (!IsEnabled(context.Policy)) return MaintenanceVerificationResult.Ok();
        if (!DatabaseExists) return MaintenanceVerificationResult.Ok();
        return VerifyCore(context, cancellationToken);
    }

    protected abstract MaintenanceAssessment AssessCore(MaintenanceAssessmentContext context, CancellationToken cancellationToken);

    protected abstract MaintenanceVerificationResult VerifyCore(MaintenanceVerificationContext context, CancellationToken cancellationToken);

    protected abstract IReadOnlyList<TRow> ReadBatch(
        MaintenanceBatchContext context, string? cursor, int takePlusOne, CancellationToken cancellationToken);

    protected abstract TKey KeyOf(TRow row);

    protected virtual string FormatCursor(TKey key)
        => key is IFormattable formattable
            ? formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture)
            : key.ToString() ?? string.Empty;

    protected abstract string? BuildArchivePayload(MaintenanceBatchContext context, IReadOnlyList<TRow> rows);

    protected abstract string BuildArchiveKey(MaintenanceBatchContext context, IReadOnlyList<TRow> rows);

    protected abstract (int Changed, long Reclaimed) ApplyBatch(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows, MaintenanceArchiveRef archive,
        CancellationToken cancellationToken);

    /// <summary>归档复核：返回本次 run 下校验失败的归档 id（按列序）。</summary>
    protected IReadOnlyList<string> FindFailedArchiveIds(
        MaintenanceVerificationContext context, CancellationToken cancellationToken)
    {
        var failed = new List<string>();
        foreach (var reference in _archive.List(context.RunId, Descriptor.DomainId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_archive.Verify(reference)) failed.Add(reference.ArchiveId);
        }
        return failed;
    }

    /// <summary>JSONL 归档载荷：逐行 JSON 以换行拼接，全空返回 null。</summary>
    protected static string? BuildJsonlArchivePayload(IEnumerable<string?> rowJsons)
    {
        var payload = string.Join("\n", rowJsons.Where(static x => !string.IsNullOrWhiteSpace(x)));
        return string.IsNullOrWhiteSpace(payload) ? null : payload;
    }

    protected virtual int SkippedCount(MaintenanceBatchContext context, IReadOnlyList<TRow> rows) => 0;

    protected virtual IReadOnlyDictionary<string, string>? BuildMetrics(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows, int changed) => null;

    protected virtual string BuildDryRunNote(MaintenanceBatchContext context, IReadOnlyList<TRow> rows)
        => "would-archive;domain=" + Descriptor.DomainId + ";rows=" + rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected virtual string BuildAppliedNote(MaintenanceBatchContext context, int changed)
        => "archived=" + changed.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";domain=" + Descriptor.DomainId;
}
