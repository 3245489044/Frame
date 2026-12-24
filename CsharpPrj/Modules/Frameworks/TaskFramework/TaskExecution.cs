#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Tasks;

public sealed class TaskIdentityResolutionContext
{
    public TaskIdentityResolutionContext(TaskRequest request, string taskId)
    {
        Request = request;
        TaskId = taskId;
    }

    public TaskRequest Request { get; }
    public string TaskId { get; }
}

public interface ITaskIdentityResolver
{
    TaskIdentity Resolve(TaskIdentityResolutionContext context);
}

public interface ITaskIdGenerator
{
    string NewTaskId(TaskRequest request);
}

public interface ITaskClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemTaskClock : ITaskClock
{
    public static SystemTaskClock Instance { get; } = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed class DefaultTaskIdGenerator : ITaskIdGenerator
{
    public static DefaultTaskIdGenerator Instance { get; } = new();

    public string NewTaskId(TaskRequest request)
        => "task-" + (string.IsNullOrWhiteSpace(request.Kind) ? "unknown" : request.Kind!.Trim().ToLowerInvariant())
           + "-" + Guid.NewGuid().ToString("N")[..16];
}

public sealed class PassThroughIdentityResolver : ITaskIdentityResolver
{
    public static PassThroughIdentityResolver Instance { get; } = new();

    public TaskIdentity Resolve(TaskIdentityResolutionContext context)
        => context.Request.Identity ?? TaskIdentity.Empty;
}

public sealed class TaskExecutionContext
{
    public TaskExecutionContext(
        TaskRequest request,
        TaskKindDescriptor kind,
        string taskId,
        TaskIdentity identity,
        TaskBudget budget,
        TaskPreflightResult preflight,
        object? hostContext = null,
        Action<string>? progress = null)
    {
        Request = request;
        Kind = kind;
        TaskId = taskId;
        Identity = identity;
        Budget = budget;
        Preflight = preflight;
        HostContext = hostContext;
        Progress = progress;
    }

    public TaskRequest Request { get; }
    public TaskKindDescriptor Kind { get; }
    public string TaskId { get; }
    public TaskIdentity Identity { get; }
    public TaskBudget Budget { get; }
    public TaskPreflightResult Preflight { get; }
    public object? HostContext { get; }
    public Action<string>? Progress { get; }
}

public interface ITaskExecutor
{
    string ExecutorId { get; }

    ValueTask<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken cancellationToken);
}
