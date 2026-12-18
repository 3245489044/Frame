using System;
using System.Collections.Generic;

namespace Modules.Frameworks.DeclarativeWorkflow;

/// <summary>声明/装配诊断（编译期或启动期）。</summary>
public sealed record WorkflowDiagnostic(
    string Code,
    string Message,
    string SourceFile = "",
    int LineNumber = 0,
    bool IsError = true);

/// <summary>单个步骤声明：handler 绑定名、条件、超时/循环、端口与恢复标记。</summary>
public sealed record WorkflowStepSpec(
    string Name,
    string Handler,
    bool AbortOnFailure = true,
    string? WhenArg = null,
    string? WhenResult = null,
    string? WhenField = null,
    string? WhenOp = null,
    string? WhenValue = null,
    string? WhenPredicate = null,
    int TimeoutMs = 0,
    int LoopMaxIterations = 0,
    IReadOnlyList<string>? InPorts = null,
    IReadOnlyList<string>? OutPorts = null,
    string? OnError = null,
    bool SideEffect = false,
    bool Resumable = false,
    string? SubFlowId = null,
    IReadOnlyDictionary<string, string>? InBindings = null,
    IReadOnlyDictionary<string, string>? OutBindings = null,
    int RetryCount = 0,
    int RetryBackoffMs = 0,
    string? RetryOn = null)
{
    public IReadOnlyList<string> InPortList => InPorts ?? Array.Empty<string>();

    public IReadOnlyList<string> OutPortList => OutPorts ?? Array.Empty<string>();
}

/// <summary>
/// 一条流程声明。Command/Action 构成路由键；Action 为空表示命令根流程。
/// </summary>
public sealed record WorkflowFlowSpec(
    string FlowId,
    string Command,
    string? Action = null,
    string? Description = null,
    IReadOnlyList<WorkflowStepSpec>? Steps = null,
    IReadOnlyDictionary<string, string>? OutputMapping = null,
    bool IsRoot = false)
{
    public IReadOnlyList<WorkflowStepSpec> StepList => Steps ?? Array.Empty<WorkflowStepSpec>();
}

/// <summary>命令声明：动作集合、默认动作、参数别名与前置声明。</summary>
public sealed record WorkflowCommandSpec(
    string Command,
    string Description = "",
    string? Schema = null,
    bool RequiresPaths = true,
    string? DefaultAction = null,
    IReadOnlyList<string>? Actions = null,
    IReadOnlyList<string>? ActionArguments = null,
    IReadOnlyList<string>? Prerequisites = null,
    string? RootFlowId = null)
{
    public IReadOnlyList<string> ActionList => Actions ?? Array.Empty<string>();

    public IReadOnlyList<string> ActionArgumentList => ActionArguments ?? Array.Empty<string>();

    public IReadOnlyList<string> PrerequisiteList => Prerequisites ?? Array.Empty<string>();
}

/// <summary>宿主无关的声明目录：命令 + 流程 + 诊断。</summary>
public sealed record WorkflowCatalogSpec(
    string Id,
    IReadOnlyList<WorkflowCommandSpec> Commands,
    IReadOnlyList<WorkflowFlowSpec> Flows,
    IReadOnlyList<WorkflowDiagnostic>? Diagnostics = null)
{
    public IReadOnlyList<WorkflowDiagnostic> DiagnosticList => Diagnostics ?? Array.Empty<WorkflowDiagnostic>();

    public bool HasErrors => DiagnosticList.Any(d => d.IsError);

    public WorkflowCommandSpec? FindCommand(string? command)
        => string.IsNullOrWhiteSpace(command)
            ? null
            : Commands.FirstOrDefault(c => string.Equals(c.Command, command, StringComparison.OrdinalIgnoreCase));

    public WorkflowFlowSpec? FindFlowById(string? flowId)
        => string.IsNullOrWhiteSpace(flowId)
            ? null
            : Flows.FirstOrDefault(f => string.Equals(f.FlowId, flowId, StringComparison.OrdinalIgnoreCase));
}

public enum WorkflowOutcomeStatus
{
    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
}

/// <summary>
/// 节点执行结果：宿主 payload 原样透传（如 ToolExecutionResult），框架只解释状态/早停/诊断。
/// </summary>
public sealed record WorkflowStepOutcome
{
    public bool IsSuccess { get; init; } = true;
    public bool IsCanceled { get; init; }
    public bool IsTimedOut { get; init; }
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
    public bool Retryable { get; init; }
    public object? Value { get; init; }
    public object? HostPayload { get; init; }
    public int? StatusCode { get; init; }
    public bool HaltAfter { get; init; }
    public string? Diagnostic { get; init; }

    public WorkflowOutcomeStatus Status
        => IsCanceled ? WorkflowOutcomeStatus.Cancelled
            : IsTimedOut ? WorkflowOutcomeStatus.TimedOut
            : IsSuccess ? WorkflowOutcomeStatus.Succeeded
            : WorkflowOutcomeStatus.Failed;

    public static WorkflowStepOutcome Success(object? value = null, object? hostPayload = null, int? statusCode = 0)
        => new()
        {
            IsSuccess = true,
            Value = value,
            HostPayload = hostPayload,
            StatusCode = statusCode,
        };

    public static WorkflowStepOutcome Fail(
        string errorCode,
        string errorMessage,
        object? hostPayload = null,
        bool retryable = false,
        int? statusCode = null,
        string? diagnostic = null)
        => new()
        {
            IsSuccess = false,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
            HostPayload = hostPayload,
            Retryable = retryable,
            StatusCode = statusCode,
            Diagnostic = diagnostic,
        };

    public static WorkflowStepOutcome Cancelled(string message = "命令已取消。", object? hostPayload = null)
        => new()
        {
            IsSuccess = false,
            IsCanceled = true,
            ErrorCode = "canceled",
            ErrorMessage = message,
            HostPayload = hostPayload,
        };

    public static WorkflowStepOutcome Timeout(string errorCode, string message, object? hostPayload = null)
        => new()
        {
            IsSuccess = false,
            IsTimedOut = true,
            ErrorCode = errorCode,
            ErrorMessage = message,
            HostPayload = hostPayload,
        };
}

/// <summary>单次执行轨迹（仅已执行步骤；跳过节点不进轨迹以保持既有 trace 口径）。</summary>
public sealed record WorkflowStepTrace(
    string Name,
    string Handler,
    bool Ok,
    bool Skipped,
    int ExitCode,
    long ElapsedMs,
    WorkflowOutcomeStatus Status,
    string? ErrorCode = null);

public sealed record WorkflowRunOptions
{
    public IReadOnlyDictionary<string, object?>? Inputs { get; init; }
    public object? HostContext { get; init; }
    public string? StepSelector { get; init; }
    public Func<object?, string, object?>? FieldAccessor { get; init; }
    public Func<WorkflowStepContext, bool>? HaltWhen { get; init; }
    public bool ContinueOnFailure { get; init; }
    /// <summary>恢复起点前置校验：对每个被跳过的副作用步骤询问宿主恢复状态；false/缺省 ⇒ 显式失败。</summary>
    public Func<WorkflowStepSpec, bool>? ResumeGuard { get; init; }
}

/// <summary>执行结果：最终 outcome（宿主 payload 原样保留）+ 轨迹 + 输出端口。</summary>
public sealed record WorkflowRunResult(
    string FlowId,
    string Command,
    string? Action,
    bool IsSuccess,
    WorkflowStepOutcome Last,
    IReadOnlyList<WorkflowStepTrace> Trace,
    IReadOnlyDictionary<string, object?> Outputs,
    bool HaltedEarly,
    string? Error = null)
{
    public object? HostPayload => Last.HostPayload;
}
