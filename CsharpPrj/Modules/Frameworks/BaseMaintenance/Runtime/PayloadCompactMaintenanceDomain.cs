#nullable enable

using System.Globalization;

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>载荷瘦身批量应用结果。</summary>
public sealed record PayloadCompactResult(int Changed, long Reclaimed);

/// <summary>
/// 通用载荷瘦身模板：按阈值扫描大载荷行 → 完整原行 JSONL 归档校验 →
/// 由适配器事务内替换为有界摘要/引用 → Verify 无超阈行残留与归档可回取。
/// 行结构与存储访问由宿主选择器/回调提供；不删除行本身。
/// </summary>
public sealed class PayloadCompactMaintenanceDomain<TRow> : ArchivedBatchMaintenanceDomain<TRow, string>
{
    public const string MinBytesOption = "payloadCompactMinBytes";

    private readonly Func<int, string?, int, IReadOnlyList<TRow>> _readPage;
    private readonly Func<IReadOnlyList<TRow>, PayloadCompactResult> _applyCompact;
    private readonly Func<int, int> _countRemaining;
    private readonly Func<TRow, string> _keyOf;
    private readonly Func<TRow, string?> _archiveRowJsonOf;
    private readonly Func<TRow, long> _originalBytesOf;
    private readonly Func<TRow, long> _compactedBytesOf;
    private readonly string _archiveKeyPrefix;
    private readonly int _defaultMinBytes;
    private readonly int _maxAssessScan;

    public PayloadCompactMaintenanceDomain(
        MaintenanceDomainDescriptor descriptor,
        string controlPlaneDbPath,
        IMaintenanceArchiveStore archiveStore,
        string databasePath,
        Func<int, string?, int, IReadOnlyList<TRow>> readPage,
        Func<IReadOnlyList<TRow>, PayloadCompactResult> applyCompact,
        Func<int, int> countRemaining,
        Func<TRow, string> keyOf,
        Func<TRow, string?> archiveRowJsonOf,
        Func<TRow, long> originalBytesOf,
        Func<TRow, long> compactedBytesOf,
        int defaultMinBytes = 4096,
        int maxAssessScan = 5000,
        string archiveKeyPrefix = "payload")
        : base(descriptor, controlPlaneDbPath, archiveStore, databasePath)
    {
        _readPage = readPage ?? throw new ArgumentNullException(nameof(readPage));
        _applyCompact = applyCompact ?? throw new ArgumentNullException(nameof(applyCompact));
        _countRemaining = countRemaining ?? throw new ArgumentNullException(nameof(countRemaining));
        _keyOf = keyOf ?? throw new ArgumentNullException(nameof(keyOf));
        _archiveRowJsonOf = archiveRowJsonOf ?? throw new ArgumentNullException(nameof(archiveRowJsonOf));
        _originalBytesOf = originalBytesOf ?? throw new ArgumentNullException(nameof(originalBytesOf));
        _compactedBytesOf = compactedBytesOf ?? throw new ArgumentNullException(nameof(compactedBytesOf));
        _archiveKeyPrefix = string.IsNullOrWhiteSpace(archiveKeyPrefix) ? "payload" : archiveKeyPrefix.Trim();
        _defaultMinBytes = Math.Max(1, defaultMinBytes);
        _maxAssessScan = Math.Max(1, maxAssessScan);
    }

    protected override MaintenanceAssessment AssessCore(
        MaintenanceAssessmentContext context, CancellationToken cancellationToken)
    {
        var minBytes = ResolveMinBytes(context.Policy);
        var scanned = 0;
        var candidates = 0;
        long reclaimable = 0;
        string? cursor = null;
        while (scanned < _maxAssessScan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageSize = Math.Min(500, _maxAssessScan - scanned);
            var page = _readPage(minBytes, cursor, pageSize);
            if (page.Count == 0) break;
            foreach (var row in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanned++;
                var original = _originalBytesOf(row);
                var compacted = _compactedBytesOf(row);
                if (compacted >= original) continue;
                candidates++;
                reclaimable += original - compacted;
            }
            if (page.Count < pageSize) break;
            cursor = _keyOf(page[^1]);
        }
        var metrics = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["minBytes"] = minBytes.ToString(CultureInfo.InvariantCulture),
            ["scanned"] = scanned.ToString(CultureInfo.InvariantCulture),
            ["candidates"] = candidates.ToString(CultureInfo.InvariantCulture),
            ["estimatedReclaimedBytes"] = reclaimable.ToString(CultureInfo.InvariantCulture),
            ["scanTruncated"] = (scanned >= _maxAssessScan).ToString().ToLowerInvariant(),
        };
        return new MaintenanceAssessment(
            candidates,
            reclaimable,
            string.Create(CultureInfo.InvariantCulture,
                $"payload-compact;minBytes={minBytes};candidates={candidates};reclaimable~={reclaimable}"),
            metrics);
    }

    protected override IReadOnlyList<TRow> ReadBatch(
        MaintenanceBatchContext context, string? cursor, int takePlusOne, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _readPage(ResolveMinBytes(context.Policy), cursor, takePlusOne);
    }

    protected override string KeyOf(TRow row) => _keyOf(row);

    protected override string? BuildArchivePayload(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows)
        => rows.Count == 0 ? null : BuildJsonlArchivePayload(rows.Select(_archiveRowJsonOf));

    protected override string BuildArchiveKey(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows)
        => $"{_archiveKeyPrefix}:{_keyOf(rows[0])}-{_keyOf(rows[^1])}";

    protected override (int Changed, long Reclaimed) ApplyBatch(
        MaintenanceBatchContext context,
        IReadOnlyList<TRow> rows,
        MaintenanceArchiveRef archive,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (rows.Count == 0) return (0, 0);
        var result = _applyCompact(rows);
        return (result.Changed, result.Reclaimed);
    }

    protected override int SkippedCount(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows)
        => rows.Count(row => _compactedBytesOf(row) >= _originalBytesOf(row));

    protected override IReadOnlyDictionary<string, string>? BuildMetrics(
        MaintenanceBatchContext context, IReadOnlyList<TRow> rows, int changed)
    {
        var reclaimable = rows.Where(row => _compactedBytesOf(row) < _originalBytesOf(row))
            .Sum(row => _originalBytesOf(row) - _compactedBytesOf(row));
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["scanned"] = rows.Count.ToString(CultureInfo.InvariantCulture),
            ["changed"] = changed.ToString(CultureInfo.InvariantCulture),
            ["skipped"] = rows.Count(row => _compactedBytesOf(row) >= _originalBytesOf(row)).ToString(CultureInfo.InvariantCulture),
            ["plannedReclaimedBytes"] = reclaimable.ToString(CultureInfo.InvariantCulture),
        };
    }

    protected override MaintenanceVerificationResult VerifyCore(
        MaintenanceVerificationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var failures = new List<string>();
        var minBytes = ResolveMinBytes(context.Policy);
        var remaining = _countRemaining(minBytes);
        if (remaining > 0)
            failures.Add(string.Create(CultureInfo.InvariantCulture, $"{Descriptor.DomainId}-payload-remaining={remaining}"));
        foreach (var failedId in FindFailedArchiveIds(context, cancellationToken))
            failures.Add($"{Descriptor.DomainId}-archive-verify-failed:" + failedId);
        return failures.Count == 0
            ? MaintenanceVerificationResult.Ok()
            : MaintenanceVerificationResult.Fail(failures.ToArray());
    }

    private int ResolveMinBytes(MaintenanceRetentionPolicy? policy)
    {
        var raw = policy?.GetOption(MinBytesOption);
        if (!string.IsNullOrWhiteSpace(raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
            return parsed;
        return _defaultMinBytes;
    }
}
