#nullable enable

using System;

namespace Modules.Frameworks.Tasks;

public enum TaskTerminalKind
{
    Succeeded = 0,
    Partial = 1,
    Failed = 2,
    Timeout = 3,
    Canceled = 4,
    Orphan = 5,
}

/// <summary>终态收敛投影：单一声明来源，描述结局对应的运行状态与 claim 状态。</summary>
public sealed record TaskTerminalProjection(
    TaskTerminalKind Kind,
    string Outcome,
    string State,
    string ClaimState);

public static class TaskTerminalProjections
{
    public static TaskTerminalProjection For(TaskTerminalKind kind) => kind switch
    {
        TaskTerminalKind.Succeeded => new(kind, "succeeded", TaskStates.Succeeded, "finished"),
        TaskTerminalKind.Partial => new(kind, "partial", TaskStates.Partial, "partial"),
        TaskTerminalKind.Timeout => new(kind, "timeout", TaskStates.Failed, "failed"),
        TaskTerminalKind.Canceled => new(kind, "canceled", TaskStates.Canceled, "failed"),
        TaskTerminalKind.Orphan => new(kind, "orphan", TaskStates.Failed, "orphaned"),
        _ => new(kind, "failed", TaskStates.Failed, "failed"),
    };
}
