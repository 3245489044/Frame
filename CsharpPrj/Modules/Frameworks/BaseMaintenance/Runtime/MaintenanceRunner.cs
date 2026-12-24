#nullable enable

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>
/// 维护执行器：维护锁 → 快照 → 按域顺序分批执行 → 域验证 → 报告/账本。
/// <para>域按 Descriptor.Order 排序；任一批次或验证失败立即停止后续域并保留可恢复快照。</para>
/// </summary>
public sealed class MaintenanceRunner
{
    private readonly List<IMaintenanceDomain> _domains = new();
    private readonly HashSet<string> _domainIds = new(StringComparer.Ordinal);
    private readonly IMaintenanceStore _store;
    private readonly IMaintenanceSnapshotStore _snapshots;
    private readonly IMaintenanceLock _lock;
    private readonly IMaintenanceClock _clock;
    private readonly IMaintenanceArchiveStore? _archiveStore;
    private readonly IMaintenanceWriterFence? _writerFence;

    public MaintenanceRunner(
        IMaintenanceStore? store = null,
        IMaintenanceSnapshotStore? snapshots = null,
        IMaintenanceLock? maintenanceLock = null,
        IMaintenanceClock? clock = null,
        IMaintenanceArchiveStore? archiveStore = null,
        IMaintenanceWriterFence? writerFence = null)
    {
        _store = store ?? new InMemoryMaintenanceStore();
        _snapshots = snapshots ?? new InMemoryMaintenanceSnapshotStore(clock);
        _lock = maintenanceLock ?? new InMemoryMaintenanceLock();
        _clock = clock ?? new SystemMaintenanceClock();
        _archiveStore = archiveStore;
        _writerFence = writerFence;
    }

    public IMaintenanceStore Store => _store;

    public IMaintenanceSnapshotStore Snapshots => _snapshots;

    public IMaintenanceLock Lock => _lock;

    public IMaintenanceArchiveStore? ArchiveStore => _archiveStore;

    public IMaintenanceWriterFence? WriterFence => _writerFence;

    public IReadOnlyList<MaintenanceDomainDescriptor> Domains
        => _domains.Select(static d => d.Descriptor).ToArray();

    public MaintenanceRunner Register(IMaintenanceDomain domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        var descriptor = domain.Descriptor;
        if (descriptor is null) throw new ArgumentException("maintenance-domain-descriptor-null");
        descriptor.Validate();
        if (!_domainIds.Add(descriptor.DomainId))
            throw new InvalidOperationException("maintenance-domain-duplicate:" + descriptor.DomainId);
        _domains.Add(domain);
        _domains.Sort(static (a, b) =>
        {
            var order = a.Descriptor.Order.CompareTo(b.Descriptor.Order);
            return order != 0
                ? order
                : StringComparer.Ordinal.Compare(a.Descriptor.DomainId, b.Descriptor.DomainId);
        });
        return this;
    }

    public MaintenanceRunReport Run(MaintenanceRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new MaintenanceRunOptions();
        options.Validate();

        var policy = options.Policy ?? new MaintenanceRetentionPolicy();
        policy.Validate();
        var policyDigest = options.ComputePolicyDigest();

        var runId = string.IsNullOrWhiteSpace(options.RunId)
            ? "maint-" + Guid.NewGuid().ToString("N")
            : options.RunId!.Trim();
        var startedAt = _clock.UtcNow;

        using var lease = _lock.TryAcquire(runId);
        if (lease is null)
        {
            return SaveFinal(new MaintenanceRunReport
            {
                RunId = runId,
                Status = MaintenanceRunStatus.Failed,
                DryRun = options.DryRun,
                PolicyDigest = policyDigest,
                Error = "maintenance-locked",
                StartedAtUtc = startedAt,
                CompletedAtUtc = _clock.UtcNow,
            });
        }

        using var fence = _writerFence?.TryAcquire(runId);
        if (_writerFence is not null && fence is null)
        {
            return SaveFinal(new MaintenanceRunReport
            {
                RunId = runId,
                Status = MaintenanceRunStatus.Failed,
                DryRun = options.DryRun,
                PolicyDigest = policyDigest,
                Error = "maintenance-writer-busy",
                StartedAtUtc = startedAt,
                CompletedAtUtc = _clock.UtcNow,
            });
        }

        MaintenanceRunReport? existing = null;
        if (options.Resume)
        {
            existing = _store.GetRun(runId);
            if (existing is null)
            {
                return SaveFinal(new MaintenanceRunReport
                {
                    RunId = runId,
                    Status = MaintenanceRunStatus.Failed,
                    DryRun = options.DryRun,
                    PolicyDigest = policyDigest,
                    Error = "maintenance-run-not-found",
                    StartedAtUtc = startedAt,
                    CompletedAtUtc = _clock.UtcNow,
                });
            }
            if (!string.IsNullOrWhiteSpace(existing.PolicyDigest)
                && !string.Equals(existing.PolicyDigest, policyDigest, StringComparison.Ordinal))
            {
                // 策略不一致时不得覆盖原运行报告，保留账本以便用原策略续跑。
                return new MaintenanceRunReport
                {
                    RunId = runId,
                    Status = MaintenanceRunStatus.Failed,
                    DryRun = options.DryRun,
                    PolicyDigest = policyDigest,
                    Error = "maintenance-policy-mismatch",
                    StartedAtUtc = existing.StartedAtUtc,
                    CompletedAtUtc = _clock.UtcNow,
                };
            }
        }

        List<IMaintenanceDomain> selected;
        var unknown = Array.Empty<string>();
        if (options.DomainIds is { Count: > 0 })
        {
            var requested = new HashSet<string>(
                options.DomainIds.Where(static id => !string.IsNullOrWhiteSpace(id)).Select(static id => id.Trim()),
                StringComparer.Ordinal);
            unknown = requested.Where(id => !_domainIds.Contains(id)).OrderBy(static id => id, StringComparer.Ordinal).ToArray();
            selected = _domains.Where(d => requested.Contains(d.Descriptor.DomainId)).ToList();
        }
        else
        {
            selected = _domains.ToList();
        }

        if (unknown.Length > 0)
        {
            return SaveFinal(new MaintenanceRunReport
            {
                RunId = runId,
                Status = MaintenanceRunStatus.Failed,
                DryRun = options.DryRun,
                PolicyDigest = policyDigest,
                Error = "maintenance-domain-unknown:" + string.Join(",", unknown),
                StartedAtUtc = startedAt,
                CompletedAtUtc = _clock.UtcNow,
            });
        }

        var archiveViolations = selected
            .Where(d => d.Descriptor.Action is MaintenanceActionKind.Compact or MaintenanceActionKind.Retire)
            .Where(d =>
            {
                var domainPolicy = options.ResolvePolicy(d.Descriptor.DomainId);
                return !domainPolicy.AllowUnarchived
                       && (!domainPolicy.ArchiveRequired || _archiveStore is null);
            })
            .Select(static d => d.Descriptor.DomainId)
            .ToArray();
        if (!options.DryRun && archiveViolations.Length > 0)
        {
            return SaveFinal(new MaintenanceRunReport
            {
                RunId = runId,
                Status = MaintenanceRunStatus.Failed,
                DryRun = options.DryRun,
                PolicyDigest = policyDigest,
                Error = "maintenance-archive-required:" + string.Join(",", archiveViolations),
                StartedAtUtc = startedAt,
                CompletedAtUtc = _clock.UtcNow,
            });
        }

        startedAt = existing?.StartedAtUtc is { } priorStarted && priorStarted != default
            ? priorStarted
            : startedAt;

        var snapshotId = existing?.SnapshotId;
        var needsSnapshot = !options.DryRun
                            && selected.Any(static d => d.Descriptor.RequiresSnapshot);
        Dictionary<string, MaintenanceAssessment>? preAssessments = null;
        if (needsSnapshot && !options.Resume && string.IsNullOrWhiteSpace(snapshotId) && selected.Count > 0)
        {
            try
            {
                var pre = new Dictionary<string, MaintenanceAssessment>(StringComparer.Ordinal);
                var anyCandidate = false;
                var probeFailed = false;
                foreach (var domain in selected)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var candidate = domain.Assess(
                            new MaintenanceAssessmentContext(
                                runId, domain.Descriptor.DomainId, options.DryRun,
                                options.ResolvePolicy(domain.Descriptor.DomainId)),
                            cancellationToken);
                        if (candidate is null) throw new InvalidOperationException("maintenance-assessment-null");
                        candidate.Validate();
                        pre[domain.Descriptor.DomainId] = candidate;
                        if (candidate.Candidates > 0) anyCandidate = true;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        probeFailed = true;
                        break;
                    }
                }
                if (!probeFailed)
                {
                    preAssessments = pre;
                    if (!anyCandidate) needsSnapshot = false;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return SaveFinal(new MaintenanceRunReport
                {
                    RunId = runId,
                    Status = MaintenanceRunStatus.Canceled,
                    DryRun = options.DryRun,
                    PolicyDigest = policyDigest,
                    Error = "canceled",
                    StartedAtUtc = startedAt,
                    CompletedAtUtc = _clock.UtcNow,
                });
            }
        }
        if (needsSnapshot && string.IsNullOrWhiteSpace(snapshotId))
        {
            try
            {
                var snapshot = _snapshots.Create(runId, options.SnapshotLabel ?? "maintenance", cancellationToken);
                snapshotId = snapshot.SnapshotId;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return SaveFinal(new MaintenanceRunReport
                {
                    RunId = runId,
                    Status = MaintenanceRunStatus.Canceled,
                    DryRun = options.DryRun,
                    PolicyDigest = policyDigest,
                    Error = "canceled",
                    StartedAtUtc = startedAt,
                    CompletedAtUtc = _clock.UtcNow,
                });
            }
            catch (Exception ex)
            {
                return SaveFinal(new MaintenanceRunReport
                {
                    RunId = runId,
                    Status = MaintenanceRunStatus.Failed,
                    DryRun = options.DryRun,
                    PolicyDigest = policyDigest,
                    Error = "snapshot-failed:" + ex.GetType().Name + ":" + ex.Message,
                    StartedAtUtc = startedAt,
                    CompletedAtUtc = _clock.UtcNow,
                });
            }
        }

        _store.SaveRun(new MaintenanceRunReport
        {
            RunId = runId,
            Status = MaintenanceRunStatus.Running,
            DryRun = options.DryRun,
            SnapshotId = snapshotId,
            PolicyDigest = policyDigest,
            StartedAtUtc = startedAt,
            CompletedAtUtc = null,
        });

        var reports = new List<MaintenanceDomainReport>(selected.Count);
        var failed = false;
        var canceled = false;
        string? firstError = null;
        var batchSize = options.BatchSize ?? 0;

        foreach (var domain in selected)
        {
            var domainId = domain.Descriptor.DomainId;
            if (failed || canceled)
            {
                reports.Add(new MaintenanceDomainReport
                {
                    DomainId = domainId,
                    Status = canceled ? MaintenanceDomainStatus.Canceled : MaintenanceDomainStatus.Skipped,
                    Error = canceled ? "canceled" : "skipped-after-failure",
                });
                continue;
            }

            var effectiveBatchSize = batchSize > 0 ? batchSize : domain.Descriptor.DefaultBatchSize;
            try
            {
                var result = ExecuteDomain(domain, runId, options, effectiveBatchSize, cancellationToken,
                    preAssessments is not null && preAssessments.TryGetValue(domainId, out var pre) ? pre : null);
                reports.Add(result.Report);
                if (result.Failed)
                {
                    failed = true;
                    firstError ??= result.Error;
                }
                else if (result.Canceled)
                {
                    canceled = true;
                    firstError ??= result.Error ?? "canceled";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                canceled = true;
                firstError ??= "canceled";
                var progress = _store.GetDomainProgress(runId, domainId);
                if (progress is not null)
                {
                    _store.SaveDomainProgress(progress with
                    {
                        Status = MaintenanceDomainStatus.Canceled,
                        Error = "canceled",
                        UpdatedAtUtc = _clock.UtcNow,
                    });
                }

                reports.Add(new MaintenanceDomainReport
                {
                    DomainId = domainId,
                    Status = MaintenanceDomainStatus.Canceled,
                    Batches = _store.ListBatches(runId, domainId),
                    Error = "canceled",
                });
            }
            catch (Exception ex)
            {
                failed = true;
                var error = "domain-failed:" + ex.GetType().Name + ":" + ex.Message;
                firstError ??= error;
                reports.Add(new MaintenanceDomainReport
                {
                    DomainId = domainId,
                    Status = MaintenanceDomainStatus.Failed,
                    Batches = _store.ListBatches(runId, domainId),
                    Error = error,
                });
            }
        }

        var status = canceled
            ? MaintenanceRunStatus.Canceled
            : failed ? MaintenanceRunStatus.Failed : MaintenanceRunStatus.Succeeded;

        var snapshotDiscarded = false;
        string? discardError = null;
        if (status == MaintenanceRunStatus.Succeeded
            && options.DiscardSnapshotOnSuccess
            && !string.IsNullOrWhiteSpace(snapshotId))
        {
            try
            {
                _snapshots.Discard(snapshotId!);
                snapshotDiscarded = true;
            }
            catch (Exception ex)
            {
                discardError = "snapshot-discard-failed:" + ex.GetType().Name + ":" + ex.Message;
            }
        }

        var finalReport = new MaintenanceRunReport
        {
            RunId = runId,
            Status = status,
            DryRun = options.DryRun,
            SnapshotId = snapshotId,
            SnapshotDiscarded = snapshotDiscarded,
            PolicyDigest = policyDigest,
            PolicyProfile = options.PolicyProfile,
            Error = CombineError(firstError, discardError),
            StartedAtUtc = startedAt,
            CompletedAtUtc = _clock.UtcNow,
            Domains = reports,
        };

        if (status == MaintenanceRunStatus.Failed
            && options.RestoreSnapshotOnFailure
            && !string.IsNullOrWhiteSpace(snapshotId))
        {
            try
            {
                _snapshots.Restore(snapshotId!, CancellationToken.None);
            }
            catch (Exception ex)
            {
                finalReport = finalReport with
                {
                    Error = (finalReport.Error ?? "maintenance-failed") + ";restore-failed:" + ex.GetType().Name + ":" + ex.Message,
                };
            }
        }

        return SaveFinal(finalReport);
    }

    public void RestoreSnapshot(string snapshotId, CancellationToken cancellationToken = default)
        => _snapshots.Restore(snapshotId, cancellationToken);

    private DomainExecution ExecuteDomain(
        IMaintenanceDomain domain,
        string runId,
        MaintenanceRunOptions options,
        int batchSize,
        CancellationToken cancellationToken,
        MaintenanceAssessment? preAssessment = null)
    {
        var descriptor = domain.Descriptor;
        var domainId = descriptor.DomainId;
        var policy = options.ResolvePolicy(domainId);
        var priorProgress = options.Resume ? _store.GetDomainProgress(runId, domainId) : null;
        var batches = options.Resume
            ? _store.ListBatches(runId, domainId).ToList()
            : new List<MaintenanceBatchOutcome>();
        var cursor = priorProgress?.Cursor;
        var batchesComplete = priorProgress?.BatchesComplete ?? false;
        var processed = batches.Where(static b => b.Succeeded).Sum(static b => b.Processed);
        var changed = batches.Where(static b => b.Succeeded).Sum(static b => b.Changed);
        var bytesReclaimed = batches.Where(static b => b.Succeeded).Sum(static b => b.BytesReclaimed);

        var progress = new MaintenanceDomainProgress
        {
            RunId = runId,
            DomainId = domainId,
            Status = MaintenanceDomainStatus.Running,
            Cursor = cursor,
            BatchesComplete = batchesComplete,
            BatchCount = batches.Count,
            Processed = processed,
            Changed = changed,
            BytesReclaimed = bytesReclaimed,
            UpdatedAtUtc = _clock.UtcNow,
        };
        _store.SaveDomainProgress(progress);

        MaintenanceAssessment assessment;
        if (preAssessment is not null)
        {
            assessment = preAssessment;
        }
        else
        {
            try
            {
                var candidate = domain.Assess(
                    new MaintenanceAssessmentContext(runId, domainId, options.DryRun, policy),
                    cancellationToken);
                if (candidate is null) throw new InvalidOperationException("maintenance-assessment-null");
                candidate.Validate();
                assessment = candidate;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var error = "assess-failed:" + ex.GetType().Name + ":" + ex.Message;
                SaveFailedProgress(progress, error);
                return DomainExecution.Failure(new MaintenanceDomainReport
                {
                    DomainId = domainId,
                    Status = MaintenanceDomainStatus.Failed,
                    Batches = batches.ToArray(),
                    Error = error,
                }, error);
            }
        }

        if (!options.Resume && assessment.Candidates == 0)
            batchesComplete = true;

        if (!batchesComplete)
        {
            var batchesThisRun = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (batchesThisRun >= options.MaxBatchesPerDomain)
                {
                    var error = "maintenance-max-batches-exceeded";
                    SaveFailedProgress(progress, error);
                    return DomainExecution.Failure(new MaintenanceDomainReport
                    {
                        DomainId = domainId,
                        Status = MaintenanceDomainStatus.Failed,
                        Assessment = assessment,
                        Batches = batches.ToArray(),
                        Error = error,
                    }, error);
                }

                var batchNumber = batches.Count + 1;
                MaintenanceBatchResult result;
                try
                {
                    result = domain.ExecuteBatch(
                        new MaintenanceBatchContext(runId, domainId, batchNumber, batchSize, cursor, options.DryRun, policy),
                        cancellationToken);
                    if (result is null) throw new InvalidOperationException("maintenance-batch-result-null");
                    result.Validate();
                    if (result.HasMore && string.Equals(result.NextCursor, cursor, StringComparison.Ordinal))
                        throw new InvalidOperationException("maintenance-batch-cursor-not-advanced");
                    if (!options.DryRun)
                        ValidateArchives(descriptor, runId, result, policy);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var error = "batch-failed:" + ex.GetType().Name + ":" + ex.Message;
                    var failedOutcome = MaintenanceBatchOutcome.Failure(
                        runId,
                        domainId,
                        batchNumber,
                        options.DryRun,
                        cursor,
                        error,
                        _clock.UtcNow);
                    batches.Add(failedOutcome);
                    _store.SaveBatch(failedOutcome);
                    progress = progress with { BatchCount = batches.Count };
                    SaveFailedProgress(progress, error);
                    return DomainExecution.Failure(new MaintenanceDomainReport
                    {
                        DomainId = domainId,
                        Status = MaintenanceDomainStatus.Failed,
                        Assessment = assessment,
                        Batches = batches.ToArray(),
                        Error = error,
                    }, error);
                }

                var outcome = MaintenanceBatchOutcome.Success(
                    runId,
                    domainId,
                    batchNumber,
                    options.DryRun,
                    result,
                    _clock.UtcNow);
                batches.Add(outcome);
                _store.SaveBatch(outcome);
                batchesThisRun++;
                processed += result.Processed;
                changed += result.Changed;
                bytesReclaimed += result.BytesReclaimed;
                cursor = result.NextCursor;
                batchesComplete = !result.HasMore;
                progress = progress with
                {
                    Status = MaintenanceDomainStatus.Running,
                    Cursor = cursor,
                    BatchesComplete = batchesComplete,
                    BatchCount = batches.Count,
                    Processed = processed,
                    Changed = changed,
                    BytesReclaimed = bytesReclaimed,
                    Error = null,
                    UpdatedAtUtc = _clock.UtcNow,
                };
                _store.SaveDomainProgress(progress);

                if (!result.HasMore) break;
            }
        }

        if (options.DryRun)
        {
            progress = progress with
            {
                Status = MaintenanceDomainStatus.Succeeded,
                Error = null,
                UpdatedAtUtc = _clock.UtcNow,
            };
            _store.SaveDomainProgress(progress);
            return DomainExecution.Success(new MaintenanceDomainReport
            {
                DomainId = domainId,
                Status = MaintenanceDomainStatus.Succeeded,
                Assessment = assessment,
                Batches = batches.ToArray(),
            });
        }

        MaintenanceVerificationResult verification;
        try
        {
            var candidate = domain.Verify(new MaintenanceVerificationContext(runId, domainId, policy), cancellationToken);
            if (candidate is null) throw new InvalidOperationException("maintenance-verification-null");
            candidate.Validate();
            verification = candidate;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            verification = MaintenanceVerificationResult.Fail(
                "verify-exception:" + ex.GetType().Name + ":" + ex.Message);
        }

        if (!verification.Passed)
        {
            var error = "verification-failed:" + string.Join(";", verification.Failures);
            SaveFailedProgress(progress, error);
            return DomainExecution.Failure(new MaintenanceDomainReport
            {
                DomainId = domainId,
                Status = MaintenanceDomainStatus.Failed,
                Assessment = assessment,
                Batches = batches.ToArray(),
                Verification = verification,
                Error = error,
            }, error);
        }

        progress = progress with
        {
            Status = MaintenanceDomainStatus.Succeeded,
            Error = null,
            UpdatedAtUtc = _clock.UtcNow,
        };
        _store.SaveDomainProgress(progress);
        return DomainExecution.Success(new MaintenanceDomainReport
        {
            DomainId = domainId,
            Status = MaintenanceDomainStatus.Succeeded,
            Assessment = assessment,
            Batches = batches.ToArray(),
            Verification = verification,
        });
    }

    private void ValidateArchives(
        MaintenanceDomainDescriptor descriptor,
        string runId,
        MaintenanceBatchResult result,
        MaintenanceRetentionPolicy policy)
    {
        var archives = result.Archives;
        if (descriptor.Action is MaintenanceActionKind.Compact or MaintenanceActionKind.Retire
            && policy.ArchiveRequired
            && !policy.AllowUnarchived
            && result.Changed > 0
            && (archives is null || archives.Count == 0))
        {
            throw new InvalidOperationException("maintenance-archive-missing:" + descriptor.DomainId);
        }
        if (archives is null || archives.Count == 0) return;
        if (_archiveStore is null)
            throw new InvalidOperationException("maintenance-archive-store-missing:" + descriptor.DomainId);
        foreach (var archive in archives)
        {
            if (!string.Equals(archive.RunId, runId, StringComparison.Ordinal)
                || !string.Equals(archive.DomainId, descriptor.DomainId, StringComparison.Ordinal))
                throw new InvalidOperationException("maintenance-archive-reference-mismatch:" + archive.ArchiveId);
            if (!_archiveStore.Verify(archive))
                throw new InvalidOperationException("maintenance-archive-verify-failed:" + archive.ArchiveId);
        }
    }

    private static string? CombineError(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return first + ";" + second;
    }

    private void SaveFailedProgress(MaintenanceDomainProgress progress, string error)
    {
        _store.SaveDomainProgress(progress with
        {
            Status = MaintenanceDomainStatus.Failed,
            Error = error,
            UpdatedAtUtc = _clock.UtcNow,
        });
    }

    private MaintenanceRunReport SaveFinal(MaintenanceRunReport report)
    {
        _store.SaveRun(report);
        return report;
    }

    private readonly record struct DomainExecution(
        MaintenanceDomainReport Report,
        bool Failed,
        bool Canceled,
        string? Error)
    {
        public static DomainExecution Success(MaintenanceDomainReport report)
            => new(report, Failed: false, Canceled: false, Error: null);

        public static DomainExecution Failure(MaintenanceDomainReport report, string error)
            => new(report, Failed: true, Canceled: false, Error: error);
    }
}
