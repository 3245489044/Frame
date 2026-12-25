#nullable enable

using System.Globalization;

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>保留窗口裁剪批量应用结果。</summary>
public sealed record RetentionPruneResult(int Changed, long Reclaimed);

/// <summary>
/// 通用保留窗口裁剪模板：按域策略 cutoff（BeforeUtc / RetentionDays，否则默认天数）分页读取
/// 终态/超期行 → JSONL 归档校验 → 事务内由适配器删除 → Verify 剩余计数归零与归档可回取。
/// 行结构由宿主选择器提供，存储访问全部由宿主回调实现。
/// </summary>
public sealed class RetentionPruneMaintenanceDomain<TRow> : ArchivedBatchMaintenanceDomain<TRow, string>
{
    private readonly Func<DateTimeOffset, string?, int, IReadOnlyList<TRow>> _readPage;
    private readonly Func<IReadOnlyList<TRow>, RetentionPruneResult> _applyDelete;
    private readonly Func<DateTimeOffset, int> _countRemaining;
    private readonly Func<TRow, string> _keyOf;
    private readonly Func<TRow, string?> _archiveRowJsonOf;
    private readonly Func<TRow, long> _estimatedBytesOf;
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _defaultRetentionDays;

    public RetentionPruneMaintenanceDomain(
        MaintenanceDomainDescriptor descriptor,
        string controlPlaneDbPath,
        IMaintenanceArchiveStore archiveStore,
        string databasePath,
        Func<DateTimeOffset, string?, int, IReadOnlyList<TRow>> readPage,
        Func<IReadOnlyList<TRow>, RetentionPruneResult> applyDelete,
        Func<DateTimeOffset, int> countRemaining,
        Func<TRow, string> keyOf,
        Func<TRow, string?> archiveRowJsonOf,
        Func<TRow, long> estimatedBytesOf,
        int defaultRetentionDays = 30,
        Func<DateTimeOffset>? clock = null)
        : base(descriptor, controlPlaneDbPath, archiveStore, databasePath)
    {
        _readPage = readPage ?? throw new ArgumentNullException(nameof(readPage));
        _applyDelete = applyDelete ?? throw new ArgumentNullException(nameof(applyDelete));
        _countRemaining = countRemaining ?? throw new ArgumentNullException(nameof(countRemaining));
        _keyOf = keyOf ?? throw new ArgumentNullException(nameof(keyOf));
        _archiveRowJsonOf = archiveRowJsonOf ?? throw new ArgumentNullException(nameof(archiveRowJsonOf));
        _estimatedBytesOf = estimatedBytesOf ?? throw new ArgumentNullException(nameof(estimatedBytesOf));
        _defaultRetentionDays = Math.Max(0, defaultRetentionDays);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    protected override MaintenanceAssessment AssessCore(
        MaintenanceAssessmentContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cutoff = ResolveCutoff(context.Policy);
        var remaining = _countRemaining(cutoff);
        var metrics = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["cutoffUtc"] = cutoff.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            ["candidates"] = remaining.ToString(CultureInfo.InvariantCulture),
            ["retentionDays"] = EffectiveRetentionDays(context.Policy).ToString(CultureInfo.InvariantCulture),
        };
        return new MaintenanceAssessment(
            remaining,
            0,
            string.Create(CultureInfo.InvariantCulture, $"retention-prune;cutoff={cutoff:o};candidates={remaining}"),
            metrics);
    }

    protected override IReadOnlyList<TRow> ReadBatch(
        MaintenanceBatchContext context, string? cursor, int takePlusOne, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cutoff = ResolveCutoff(context.Policy);
        return _readPage(cutoff, cursor, takePlusOne);
    }

    protected override string KeyOf(TRow row) => _keyOf(row);

    protected override string? BuildArchivePayload(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows)
        => rows.Count == 0 ? null : BuildJsonlArchivePayload(rows.Select(_archiveRowJsonOf));

    protected override string BuildArchiveKey(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows)
        => $"{Descriptor.DomainId}:{_keyOf(rows[0])}-{_keyOf(rows[^1])}";

    protected override (int Changed, long Reclaimed) ApplyBatch(
        MaintenanceBatchContext context,
        IReadOnlyList<TRow> rows,
        MaintenanceArchiveRef archive,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (rows.Count == 0) return (0, 0);
        var applied = _applyDelete(rows);
        return (applied.Changed, applied.Reclaimed);
    }

    protected override MaintenanceVerificationResult VerifyCore(
        MaintenanceVerificationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var failures = new List<string>();
        var cutoff = ResolveCutoff(context.Policy);
        var remaining = _countRemaining(cutoff);
        if (remaining > 0)
            failures.Add(string.Create(CultureInfo.InvariantCulture, $"{Descriptor.DomainId}-remaining={remaining}"));
        foreach (var failedId in FindFailedArchiveIds(context, cancellationToken))
            failures.Add($"{Descriptor.DomainId}-archive-verify-failed:" + failedId);
        return failures.Count == 0
            ? MaintenanceVerificationResult.Ok()
            : MaintenanceVerificationResult.Fail(failures.ToArray());
    }

    private DateTimeOffset ResolveCutoff(MaintenanceRetentionPolicy? policy)
    {
        var now = _clock();
        var resolved = policy?.ResolveCutoff(now);
        return resolved ?? now.AddDays(-EffectiveRetentionDays(policy));
    }

    private int EffectiveRetentionDays(MaintenanceRetentionPolicy? policy)
        => policy?.RetentionDays ?? _defaultRetentionDays;
}
