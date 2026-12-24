using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Modules.Frameworks.ToolPlatform;

public enum JobHandleKind
{
    Succeeded,
    Skipped,
    Failed,
}

public sealed record JobHandleResult(
    JobHandleKind Kind,
    string? ResultDigest = null,
    string? ResultJson = null,
    string? Error = null,
    string? WarningPrefix = null,
    object? Context = null)
{
    public static JobHandleResult Success(string? resultDigest, string? resultJson, object? context = null)
        => new(JobHandleKind.Succeeded, resultDigest, resultJson, Context: context);

    public static JobHandleResult Skip(string? resultDigest, string? resultJson, object? context = null)
        => new(JobHandleKind.Skipped, resultDigest, resultJson, Context: context);

    public static JobHandleResult Failure(string error, string warningPrefix = "job-failed")
        => new(JobHandleKind.Failed, Error: error, WarningPrefix: warningPrefix);
}

public sealed record JobDrainOptions
{
    public int MaxJobs { get; init; } = 20;
    public int TimeoutMs { get; init; } = 60000;
    public int MinLeaseSeconds { get; init; } = 120;
    public int LeaseGraceSeconds { get; init; } = 30;
    public int BaseBackoffSeconds { get; init; } = WorkBackoffPolicy.DefaultBaseSeconds;
    public string TimeoutError { get; init; } = "timeout_or_canceled";
    public string TimeoutWarningPrefix { get; init; } = "job-timeout";
    public string ExceptionWarningPrefix { get; init; } = "job-exception";
    public string CanceledError { get; init; } = "worker_canceled";
}

public sealed record JobDrainQueue<TJob>
{
    public required Func<string, int, TJob?> ClaimNext { get; init; }
    public required Func<string, TJob, JobHandleResult, bool> Complete { get; init; }
    public required Func<string, TJob, string, int, JobFailOutcome> FailOrRetry { get; init; }
    public required Func<TJob, string> JobIdOf { get; init; }
}

public sealed record JobDrainHooks<TJob>
{
    public Action<TJob>? OnClaimed { get; init; }
    public Action<TJob, JobHandleResult>? OnCompleted { get; init; }
    public Action<TJob, string, JobFailOutcome>? OnFailed { get; init; }
    public IList<string>? Warnings { get; init; }
}

public sealed record JobDrainResult(
    int Claimed,
    int Succeeded,
    int Failed,
    int DeadLetter,
    IReadOnlyList<string> Warnings,
    int Skipped = 0);

/// <summary>
/// 批量作业抽取骨架：限额与超时/取消控制、租约折算、认领 → 处理器 → 完成/失败退避/死信；
/// 业务 DTO、预算、指标与生命周期反馈通过队列端口与 hooks 注入。
/// </summary>
public sealed class JobDrainer<TJob>
{
    private readonly JobDrainQueue<TJob> _queue;

    public JobDrainer(JobDrainQueue<TJob> queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public JobDrainResult Drain(
        string dbPath,
        JobDrainOptions options,
        Func<TJob, CancellationToken, JobHandleResult> handle,
        JobDrainHooks<TJob>? hooks = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handle);
        var warnings = hooks?.Warnings ?? new List<string>();
        var limit = Math.Max(1, options.MaxJobs);
        var stopwatch = Stopwatch.StartNew();
        var claimed = 0;
        var succeeded = 0;
        var failed = 0;
        var dead = 0;
        var skipped = 0;

        for (var i = 0; i < limit; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (options.TimeoutMs > 0 && stopwatch.ElapsedMilliseconds >= options.TimeoutMs) break;
            var remainingMs = options.TimeoutMs > 0
                ? (int)Math.Max(1, options.TimeoutMs - stopwatch.ElapsedMilliseconds)
                : 0;
            var minLease = Math.Max(10, options.MinLeaseSeconds);
            var leaseSeconds = remainingMs > 0
                ? Math.Max(minLease, (remainingMs + 999) / 1000 + Math.Max(0, options.LeaseGraceSeconds))
                : minLease;
            var job = _queue.ClaimNext(dbPath, leaseSeconds);
            if (job is null) break;
            claimed++;
            var jobId = _queue.JobIdOf(job);
            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (remainingMs > 0) jobCts.CancelAfter(remainingMs);
            try
            {
                hooks?.OnClaimed?.Invoke(job);
                var result = handle(job, jobCts.Token);
                if (result.Kind == JobHandleKind.Failed)
                {
                    HandleFailure(result.Error ?? "job_failed", result.WarningPrefix ?? "job-failed");
                    continue;
                }
                _queue.Complete(dbPath, job, result);
                if (result.Kind == JobHandleKind.Skipped) skipped++;
                else succeeded++;
                hooks?.OnCompleted?.Invoke(job, result);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                HandleFailure(options.TimeoutError, options.TimeoutWarningPrefix);
            }
            catch (OperationCanceledException)
            {
                _queue.FailOrRetry(dbPath, job, options.CanceledError, options.BaseBackoffSeconds);
                throw;
            }
            catch (Exception ex)
            {
                HandleFailure(ex.GetType().Name + ":" + ex.Message, options.ExceptionWarningPrefix);
            }

            void HandleFailure(string error, string warningPrefix)
            {
                failed++;
                var outcome = _queue.FailOrRetry(dbPath, job, error, options.BaseBackoffSeconds);
                if (outcome.DeadLettered) dead++;
                hooks?.OnFailed?.Invoke(job, error, outcome);
                warnings.Add(warningPrefix + ":" + jobId + ":" + error);
            }
        }
        IReadOnlyList<string> resultWarnings = warnings as IReadOnlyList<string> ?? warnings.ToList();
        return new JobDrainResult(claimed, succeeded, failed, dead, resultWarnings, skipped);
    }
}
