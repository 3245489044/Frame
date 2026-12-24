#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Tasks;

public sealed class TaskKernel
{
    private readonly TaskKindRegistry _registry;
    private readonly Dictionary<string, ITaskExecutor> _executors;
    private readonly PreflightPipeline _preflight;
    private readonly ITaskStore? _store;
    private readonly ITaskClock _clock;
    private readonly ITaskIdGenerator _idGenerator;
    private readonly ITaskIdentityResolver _identityResolver;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new(StringComparer.OrdinalIgnoreCase);

    public TaskKernel(
        TaskKindRegistry registry,
        IEnumerable<ITaskExecutor> executors,
        PreflightPipeline? preflight = null,
        ITaskStore? store = null,
        ITaskClock? clock = null,
        ITaskIdGenerator? idGenerator = null,
        ITaskIdentityResolver? identityResolver = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _executors = new Dictionary<string, ITaskExecutor>(StringComparer.OrdinalIgnoreCase);
        foreach (var executor in executors ?? Array.Empty<ITaskExecutor>())
        {
            ArgumentNullException.ThrowIfNull(executor);
            if (string.IsNullOrWhiteSpace(executor.ExecutorId))
                throw new ArgumentException("task-executor-id-empty");
            if (!_executors.TryAdd(executor.ExecutorId, executor))
                throw new InvalidOperationException("task-executor-duplicate:" + executor.ExecutorId);
        }

        foreach (var kind in _registry.All)
        {
            if (!_executors.ContainsKey(kind.ExecutorId))
                throw new InvalidOperationException("task-executor-missing:" + kind.Kind + "->" + kind.ExecutorId);
        }

        _preflight = preflight ?? new PreflightPipeline();
        _store = store;
        _clock = clock ?? SystemTaskClock.Instance;
        _idGenerator = idGenerator ?? DefaultTaskIdGenerator.Instance;
        _identityResolver = identityResolver ?? PassThroughIdentityResolver.Instance;
    }

    public TaskKindRegistry Registry => _registry;

    public async ValueTask<TaskResponse> PlanAsync(
        TaskRequest request,
        object? hostContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_registry.TryGet(request.Kind, out var kind))
            return UnknownKindResponse(request, TaskActions.Plan);

        var taskId = _idGenerator.NewTaskId(request);
        var identity = _identityResolver.Resolve(new TaskIdentityResolutionContext(request, taskId));
        var budget = request.Budget ?? new TaskBudget();
        var preflight = await RunPreflightAsync(
            new TaskPreflightContext(request, kind, taskId, identity, budget, hostContext),
            kind,
            cancellationToken).ConfigureAwait(false);

        return new TaskResponse
        {
            Ok = preflight.Ready,
            TaskId = taskId,
            Kind = kind.Kind,
            Action = TaskActions.Plan,
            State = preflight.Ready ? TaskStates.Planned : TaskStates.Failed,
            Summary = preflight.Ready ? "planned" : FirstFailureMessage(preflight),
            Plan = preflight.Plan,
            Preflight = preflight,
            Error = preflight.Ready
                ? null
                : TaskError.Of(TaskErrorCodes.PreflightFailed, FirstFailureMessage(preflight), next: preflight.Next),
        };
    }

    public async ValueTask<TaskResponse> RunAsync(
        TaskRequest request,
        object? hostContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var action = string.IsNullOrWhiteSpace(request.Action) ? TaskActions.Run : request.Action.Trim().ToLowerInvariant();
        if (!string.Equals(action, TaskActions.Run, StringComparison.Ordinal))
            return InvalidRequestResponse(request, action, "run action required");

        if (!_registry.TryGet(request.Kind, out var kind))
            return UnknownKindResponse(request, TaskActions.Run);

        if (!_executors.TryGetValue(kind.ExecutorId, out var executor))
            return FailureResponse(request, TaskActions.Run, TaskErrorCodes.InvalidRequest,
                "task-executor-missing:" + kind.ExecutorId);

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey) && _store is not null)
        {
            var existing = await _store.FindByIdempotencyKeyAsync(request.IdempotencyKey!, cancellationToken).ConfigureAwait(false);
            if (existing is not null && IsReusable(existing.State))
                return ResponseFromRecord(existing);
        }

        var taskId = _idGenerator.NewTaskId(request);
        var identity = _identityResolver.Resolve(new TaskIdentityResolutionContext(request, taskId));
        var budget = request.Budget ?? new TaskBudget();
        var preflight = await RunPreflightAsync(
            new TaskPreflightContext(request, kind, taskId, identity, budget, hostContext),
            kind,
            cancellationToken).ConfigureAwait(false);

        if (!preflight.Ready)
        {
            var error = TaskError.Of(TaskErrorCodes.PreflightFailed, FirstFailureMessage(preflight), next: preflight.Next);
            var failedRecord = new TaskRecord
            {
                TaskId = taskId,
                Kind = kind.Kind,
                Action = TaskActions.Run,
                State = TaskStates.Failed,
                CreatedAtUtc = _clock.UtcNow,
                CompletedAtUtc = _clock.UtcNow,
                Identity = identity,
                BatchId = request.BatchId,
                IdempotencyKey = request.IdempotencyKey,
                Summary = error.Message,
                Error = error,
                Diagnostics = preflight.Checks
                    .Where(static c => !c.Ok)
                    .Select(c => new TaskDiagnostic
                    {
                        Code = c.Code ?? TaskErrorCodes.PreflightFailed,
                        Message = c.Message ?? c.Name,
                        Severity = "error",
                    })
                    .ToArray(),
            };
            await SaveAsync(failedRecord, cancellationToken).ConfigureAwait(false);
            return new TaskResponse
            {
                Ok = false,
                TaskId = taskId,
                Kind = kind.Kind,
                Action = TaskActions.Run,
                State = TaskStates.Failed,
                Summary = error.Message,
                Plan = preflight.Plan,
                Preflight = preflight,
                Error = error,
                Diagnostics = failedRecord.Diagnostics,
                Task = failedRecord,
            };
        }

        var startedAt = _clock.UtcNow;
        var running = new TaskRecord
        {
            TaskId = taskId,
            Kind = kind.Kind,
            Action = TaskActions.Run,
            State = TaskStates.Running,
            CreatedAtUtc = startedAt,
            StartedAtUtc = startedAt,
            Identity = identity,
            BatchId = request.BatchId,
            IdempotencyKey = request.IdempotencyKey,
            Summary = "running",
        };
        await SaveAsync(running, cancellationToken).ConfigureAwait(false);

        using var timeoutCts = budget.TimeoutSec is > 0
            ? new CancellationTokenSource(TimeSpan.FromSeconds(budget.TimeoutSec.Value))
            : null;
        using var linkedCts = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        _running[taskId] = linkedCts;

        TaskExecutionResult result;
        try
        {
            var context = new TaskExecutionContext(
                request,
                kind,
                taskId,
                identity,
                budget,
                preflight,
                hostContext,
                progress: static _ => { });
            result = await executor.ExecuteAsync(context, linkedCts.Token).ConfigureAwait(false)
                     ?? TaskExecutionResult.Failed(TaskErrorCodes.ExecutorFailed, "executor returned null");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = TaskExecutionResult.Canceled("canceled");
        }
        catch (OperationCanceledException) when (timeoutCts is not null)
        {
            result = TaskExecutionResult.Failed(
                TaskErrorCodes.Timeout,
                $"task timeout after {budget.TimeoutSec}s",
                retryable: true,
                next: "increase budget.timeoutSec or narrow task scope");
        }
        catch (Exception ex)
        {
            result = TaskExecutionResult.Failed(TaskErrorCodes.ExecutorFailed, ex.Message);
        }
        finally
        {
            _running.TryRemove(taskId, out _);
        }

        var completedAt = _clock.UtcNow;
        var durationMs = Math.Max(0, (long)(completedAt - startedAt).TotalMilliseconds);
        if (string.Equals(result.State, TaskStates.Failed, StringComparison.OrdinalIgnoreCase)
            && result.Error is null)
        {
            result = new TaskExecutionResult
            {
                State = TaskStates.Failed,
                Summary = result.Summary ?? "task failed",
                Data = result.Data,
                Error = TaskError.Of(TaskErrorCodes.ExecutorFailed, result.Summary ?? "task failed"),
                Artifacts = result.Artifacts,
                ReportId = result.ReportId,
                Diagnostics = result.Diagnostics,
            };
        }

        var record = new TaskRecord
        {
            TaskId = taskId,
            Kind = kind.Kind,
            Action = TaskActions.Run,
            State = result.State,
            CreatedAtUtc = startedAt,
            StartedAtUtc = startedAt,
            CompletedAtUtc = completedAt,
            DurationMs = durationMs,
            Identity = identity,
            BatchId = request.BatchId,
            IdempotencyKey = request.IdempotencyKey,
            Summary = result.Summary,
            Data = result.Data,
            Error = result.Error,
            Artifacts = result.Artifacts,
            Diagnostics = result.Diagnostics,
            ReportId = result.ReportId,
        };
        await SaveAsync(record, cancellationToken).ConfigureAwait(false);

        return new TaskResponse
        {
            Ok = result.State is TaskStates.Succeeded or TaskStates.Partial,
            TaskId = taskId,
            Kind = kind.Kind,
            Action = TaskActions.Run,
            State = result.State,
            Summary = result.Summary,
            Data = result.Data,
            Plan = preflight.Plan,
            Preflight = preflight,
            Error = result.Error,
            Artifacts = result.Artifacts,
            Diagnostics = result.Diagnostics,
            ReportId = result.ReportId,
            Task = record,
        };
    }

    public async ValueTask<TaskResponse> GetAsync(string taskId, CancellationToken cancellationToken = default)
    {
        if (_store is null)
            return FailureResponse(null, TaskActions.Status, TaskErrorCodes.NotFound, "task store unavailable");
        var record = await _store.GetAsync(taskId, cancellationToken).ConfigureAwait(false);
        return record is null
            ? FailureResponse(null, TaskActions.Status, TaskErrorCodes.NotFound, "task not found:" + taskId)
            : ResponseFromRecord(record);
    }

    public async ValueTask<TaskResponse> ListAsync(TaskQuery? query = null, CancellationToken cancellationToken = default)
    {
        if (_store is null)
            return FailureResponse(null, TaskActions.List, TaskErrorCodes.NotFound, "task store unavailable");
        var records = await _store.ListAsync(query ?? new TaskQuery(), cancellationToken).ConfigureAwait(false);
        return new TaskResponse
        {
            Ok = true,
            Action = TaskActions.List,
            State = TaskStates.Succeeded,
            Tasks = records,
        };
    }

    public async ValueTask<TaskResponse> CancelAsync(string taskId, CancellationToken cancellationToken = default)
    {
        if (_running.TryGetValue(taskId, out var cts))
        {
            cts.Cancel();
            var record = _store is null ? null : await _store.GetAsync(taskId, cancellationToken).ConfigureAwait(false);
            return new TaskResponse
            {
                Ok = true,
                TaskId = taskId,
                Kind = record?.Kind ?? string.Empty,
                Action = TaskActions.Cancel,
                State = TaskStates.Canceled,
                Summary = "cancel requested",
                Task = record,
            };
        }

        if (_store is not null)
        {
            var record = await _store.GetAsync(taskId, cancellationToken).ConfigureAwait(false);
            if (record is not null)
            {
                return new TaskResponse
                {
                    Ok = true,
                    TaskId = record.TaskId,
                    Kind = record.Kind,
                    Action = TaskActions.Cancel,
                    State = record.State,
                    Summary = IsTerminal(record.State) ? "already terminal" : "not running",
                    Task = record,
                    Error = record.Error,
                };
            }
        }

        return FailureResponse(null, TaskActions.Cancel, TaskErrorCodes.NotFound, "task not found:" + taskId);
    }

    private async ValueTask<TaskPreflightResult> RunPreflightAsync(
        TaskPreflightContext context,
        TaskKindDescriptor kind,
        CancellationToken cancellationToken)
    {
        if (!kind.RequiresPreflight)
            return new TaskPreflightResult { Ready = true };
        return await _preflight.RunAsync(context, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask SaveAsync(TaskRecord record, CancellationToken cancellationToken)
    {
        if (_store is null)
            return;
        await _store.SaveAsync(record, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsReusable(string? state)
        => state is TaskStates.Planned or TaskStates.Running or TaskStates.Succeeded or TaskStates.Partial;

    private static bool IsTerminal(string? state)
        => state is TaskStates.Succeeded or TaskStates.Partial or TaskStates.Failed or TaskStates.Canceled or TaskStates.Skipped;

    private static string FirstFailureMessage(TaskPreflightResult preflight)
    {
        var failed = preflight.Checks.FirstOrDefault(static c => !c.Ok);
        if (failed is not null && !string.IsNullOrWhiteSpace(failed.Message))
            return failed.Message!;
        return "preflight failed";
    }

    private static TaskResponse UnknownKindResponse(TaskRequest request, string action)
        => new()
        {
            Ok = false,
            Kind = request.Kind ?? string.Empty,
            Action = action,
            State = TaskStates.Failed,
            Summary = "task kind unknown:" + (request.Kind ?? string.Empty),
            Error = TaskError.Of(TaskErrorCodes.InvalidRequest, "task kind unknown:" + (request.Kind ?? string.Empty)),
        };

    private static TaskResponse InvalidRequestResponse(TaskRequest request, string action, string message)
        => new()
        {
            Ok = false,
            Kind = request.Kind ?? string.Empty,
            Action = action,
            State = TaskStates.Failed,
            Summary = message,
            Error = TaskError.Of(TaskErrorCodes.InvalidRequest, message),
        };

    private static TaskResponse FailureResponse(TaskRequest? request, string action, string code, string message)
        => new()
        {
            Ok = false,
            Kind = request?.Kind ?? string.Empty,
            Action = action,
            State = TaskStates.Failed,
            Summary = message,
            Error = TaskError.Of(code, message),
        };

    private static TaskResponse ResponseFromRecord(TaskRecord record)
        => new()
        {
            Ok = true,
            TaskId = record.TaskId,
            Kind = record.Kind,
            Action = record.Action,
            State = record.State,
            Summary = record.Summary,
            Data = record.Data,
            Error = record.Error,
            Artifacts = record.Artifacts,
            Diagnostics = record.Diagnostics,
            ReportId = record.ReportId,
            Task = record,
        };
}
