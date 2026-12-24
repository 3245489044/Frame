#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Frameworks.Tasks;

public static class TaskSchemas
{
    public const string RequestV1 = "agent-task-v1";
    public const string ResponseV1 = "agent-task-response-v1";
}

public static class TaskActions
{
    public const string Plan = "plan";
    public const string Run = "run";
    public const string Status = "status";
    public const string Result = "result";
    public const string List = "list";
    public const string Cancel = "cancel";
}

public static class TaskStates
{
    public const string Created = "created";
    public const string Planned = "planned";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Partial = "partial";
    public const string Failed = "failed";
    public const string Canceled = "canceled";
    public const string Skipped = "skipped";
}

public static class TaskErrorCodes
{
    public const string InvalidRequest = "invalid_request";
    public const string PreflightFailed = "preflight_failed";
    public const string BudgetExceeded = "budget_exceeded";
    public const string Canceled = "canceled";
    public const string Timeout = "timeout";
    public const string ExecutorFailed = "executor_failed";
    public const string Conflict = "conflict";
    public const string NotFound = "not_found";
}

public enum TaskSideEffect
{
    None = 0,
    ReadOnly = 1,
    Mutating = 2,
    External = 3,
}

public enum TaskExecutionMode
{
    Sync = 0,
    Async = 1,
    SyncOrAsync = 2,
}

public sealed class TaskIdentity
{
    [JsonPropertyName("taskKey")]
    public string? TaskKey { get; init; }

    [JsonPropertyName("runId")]
    public string? RunId { get; init; }

    [JsonPropertyName("sessionId")]
    public string? SessionId { get; init; }

    public static TaskIdentity Empty { get; } = new();
}

public sealed class TaskBudget
{
    [JsonPropertyName("timeoutSec")]
    public int? TimeoutSec { get; init; }

    [JsonPropertyName("maxInputChars")]
    public int? MaxInputChars { get; init; }

    [JsonPropertyName("limits")]
    public Dictionary<string, string>? Limits { get; init; }
}

public sealed class TaskRequest
{
    [JsonPropertyName("schema")]
    public string Schema { get; init; } = TaskSchemas.RequestV1;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("action")]
    public string Action { get; init; } = TaskActions.Run;

    [JsonPropertyName("input")]
    public JsonElement? Input { get; init; }

    [JsonPropertyName("options")]
    public JsonElement? Options { get; init; }

    [JsonPropertyName("budget")]
    public TaskBudget? Budget { get; init; }

    [JsonPropertyName("identity")]
    public TaskIdentity? Identity { get; init; }

    [JsonPropertyName("idempotencyKey")]
    public string? IdempotencyKey { get; init; }

    [JsonPropertyName("batchId")]
    public string? BatchId { get; init; }

    [JsonPropertyName("report")]
    public string? Report { get; init; }
}

public sealed class TaskKindDescriptor
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("actions")]
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();

    [JsonPropertyName("inputSchema")]
    public string InputSchema { get; init; } = "{}";

    [JsonPropertyName("executorId")]
    public string ExecutorId { get; init; } = string.Empty;

    [JsonPropertyName("executionMode")]
    public TaskExecutionMode ExecutionMode { get; init; } = TaskExecutionMode.Sync;

    [JsonPropertyName("sideEffect")]
    public TaskSideEffect SideEffect { get; init; } = TaskSideEffect.Mutating;

    [JsonPropertyName("requiresPreflight")]
    public bool RequiresPreflight { get; init; } = true;

    [JsonPropertyName("supportsReport")]
    public bool SupportsReport { get; init; }

    public bool SupportsAsync => ExecutionMode is TaskExecutionMode.Async or TaskExecutionMode.SyncOrAsync;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Kind))
            throw new ArgumentException("task-kind-empty");
        if (string.IsNullOrWhiteSpace(ExecutorId))
            throw new ArgumentException("task-executor-id-empty:" + Kind);
        if (string.IsNullOrWhiteSpace(InputSchema))
            throw new ArgumentException("task-input-schema-empty:" + Kind);
        if (ExecutionMode == TaskExecutionMode.Async && SideEffect == TaskSideEffect.None)
            throw new ArgumentException("task-async-readonly-invalid:" + Kind);
        foreach (var action in Actions)
        {
            if (string.IsNullOrWhiteSpace(action))
                throw new ArgumentException("task-kind-action-empty:" + Kind);
        }
    }
}

public sealed class TaskCheck
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("code")]
    public string? Code { get; init; }
}

public sealed class TaskDiagnostic
{
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("severity")]
    public string Severity { get; init; } = "info";

    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }
}

public sealed class TaskArtifact
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("path")]
    public string? Path { get; init; }

    [JsonPropertyName("digest")]
    public string? Digest { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }
}

public sealed class TaskError
{
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("retryable")]
    public bool Retryable { get; init; }

    [JsonPropertyName("next")]
    public string? Next { get; init; }

    [JsonPropertyName("details")]
    public JsonElement? Details { get; init; }

    public static TaskError Of(string code, string message, bool retryable = false, string? next = null, JsonElement? details = null)
        => new()
        {
            Code = code,
            Message = message,
            Retryable = retryable,
            Next = next,
            Details = details,
        };
}

public sealed class TaskBudgetPlan
{
    [JsonPropertyName("withinBudget")]
    public bool WithinBudget { get; init; } = true;

    [JsonPropertyName("estimatedInputChars")]
    public int EstimatedInputChars { get; init; }

    [JsonPropertyName("maxInputChars")]
    public int? MaxInputChars { get; init; }

    [JsonPropertyName("suggestedDrops")]
    public IReadOnlyList<string> SuggestedDrops { get; init; } = Array.Empty<string>();

    [JsonPropertyName("suggestedBatches")]
    public IReadOnlyList<IReadOnlyList<string>> SuggestedBatches { get; init; } = Array.Empty<IReadOnlyList<string>>();

    [JsonPropertyName("detail")]
    public JsonElement? Detail { get; init; }
}

public sealed class TaskPreflightResult
{
    [JsonPropertyName("ready")]
    public bool Ready { get; init; }

    [JsonPropertyName("checks")]
    public IReadOnlyList<TaskCheck> Checks { get; init; } = Array.Empty<TaskCheck>();

    [JsonPropertyName("plan")]
    public TaskBudgetPlan? Plan { get; init; }

    [JsonPropertyName("next")]
    public string? Next { get; init; }

    [JsonPropertyName("detail")]
    public JsonElement? Detail { get; init; }
}

public sealed class TaskExecutionResult
{
    [JsonPropertyName("state")]
    public string State { get; init; } = TaskStates.Succeeded;

    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }

    [JsonPropertyName("error")]
    public TaskError? Error { get; init; }

    [JsonPropertyName("artifacts")]
    public IReadOnlyList<TaskArtifact> Artifacts { get; init; } = Array.Empty<TaskArtifact>();

    [JsonPropertyName("reportId")]
    public string? ReportId { get; init; }

    [JsonPropertyName("diagnostics")]
    public IReadOnlyList<TaskDiagnostic> Diagnostics { get; init; } = Array.Empty<TaskDiagnostic>();

    public static TaskExecutionResult Succeeded(
        string? summary = null,
        JsonElement? data = null,
        IReadOnlyList<TaskArtifact>? artifacts = null,
        string? reportId = null,
        IReadOnlyList<TaskDiagnostic>? diagnostics = null)
        => new()
        {
            State = TaskStates.Succeeded,
            Summary = summary,
            Data = data,
            Artifacts = artifacts ?? Array.Empty<TaskArtifact>(),
            ReportId = reportId,
            Diagnostics = diagnostics ?? Array.Empty<TaskDiagnostic>(),
        };

    public static TaskExecutionResult Partial(
        string summary,
        string? code = null,
        string? message = null,
        JsonElement? data = null,
        IReadOnlyList<TaskArtifact>? artifacts = null,
        IReadOnlyList<TaskDiagnostic>? diagnostics = null)
        => new()
        {
            State = TaskStates.Partial,
            Summary = summary,
            Data = data,
            Error = string.IsNullOrWhiteSpace(code) ? null : TaskError.Of(code!, message ?? summary),
            Artifacts = artifacts ?? Array.Empty<TaskArtifact>(),
            Diagnostics = diagnostics ?? Array.Empty<TaskDiagnostic>(),
        };

    public static TaskExecutionResult Failed(
        string code,
        string message,
        bool retryable = false,
        string? next = null,
        JsonElement? details = null,
        IReadOnlyList<TaskDiagnostic>? diagnostics = null)
        => new()
        {
            State = TaskStates.Failed,
            Summary = message,
            Error = TaskError.Of(code, message, retryable, next, details),
            Diagnostics = diagnostics ?? Array.Empty<TaskDiagnostic>(),
        };

    public static TaskExecutionResult Canceled(string? message = null)
        => new()
        {
            State = TaskStates.Canceled,
            Summary = message ?? "canceled",
            Error = TaskError.Of(TaskErrorCodes.Canceled, message ?? "canceled"),
        };
}

public sealed record TaskRecord
{
    [JsonPropertyName("taskId")]
    public string TaskId { get; init; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; init; } = TaskStates.Created;

    [JsonPropertyName("createdAtUtc")]
    public DateTimeOffset CreatedAtUtc { get; init; }

    [JsonPropertyName("startedAtUtc")]
    public DateTimeOffset? StartedAtUtc { get; init; }

    [JsonPropertyName("completedAtUtc")]
    public DateTimeOffset? CompletedAtUtc { get; init; }

    [JsonPropertyName("durationMs")]
    public long DurationMs { get; init; }

    [JsonPropertyName("identity")]
    public TaskIdentity Identity { get; init; } = TaskIdentity.Empty;

    [JsonPropertyName("batchId")]
    public string? BatchId { get; init; }

    [JsonPropertyName("idempotencyKey")]
    public string? IdempotencyKey { get; init; }

    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }

    [JsonPropertyName("error")]
    public TaskError? Error { get; init; }

    [JsonPropertyName("artifacts")]
    public IReadOnlyList<TaskArtifact> Artifacts { get; init; } = Array.Empty<TaskArtifact>();

    [JsonPropertyName("diagnostics")]
    public IReadOnlyList<TaskDiagnostic> Diagnostics { get; init; } = Array.Empty<TaskDiagnostic>();

    [JsonPropertyName("reportId")]
    public string? ReportId { get; init; }
}

public sealed class TaskQuery
{
    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("action")]
    public string? Action { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }

    [JsonPropertyName("batchId")]
    public string? BatchId { get; init; }

    [JsonPropertyName("idempotencyKey")]
    public string? IdempotencyKey { get; init; }

    [JsonPropertyName("limit")]
    public int Limit { get; init; } = 20;

    [JsonPropertyName("offset")]
    public int Offset { get; init; }
}

public sealed class TaskResponse
{
    [JsonPropertyName("schema")]
    public string Schema { get; init; } = TaskSchemas.ResponseV1;

    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("taskId")]
    public string TaskId { get; init; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; init; } = TaskStates.Failed;

    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }

    [JsonPropertyName("plan")]
    public TaskBudgetPlan? Plan { get; init; }

    [JsonPropertyName("preflight")]
    public TaskPreflightResult? Preflight { get; init; }

    [JsonPropertyName("error")]
    public TaskError? Error { get; init; }

    [JsonPropertyName("artifacts")]
    public IReadOnlyList<TaskArtifact> Artifacts { get; init; } = Array.Empty<TaskArtifact>();

    [JsonPropertyName("diagnostics")]
    public IReadOnlyList<TaskDiagnostic> Diagnostics { get; init; } = Array.Empty<TaskDiagnostic>();

    [JsonPropertyName("reportId")]
    public string? ReportId { get; init; }

    [JsonPropertyName("task")]
    public TaskRecord? Task { get; init; }

    [JsonPropertyName("tasks")]
    public IReadOnlyList<TaskRecord>? Tasks { get; init; }
}
