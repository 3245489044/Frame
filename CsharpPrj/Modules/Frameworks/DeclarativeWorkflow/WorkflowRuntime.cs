using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.DeclarativeWorkflow;

/// <summary>步骤执行上下文：宿主上下文 + 规范化输入 + 共享端口 + 步骤输出。</summary>
public sealed class WorkflowStepContext
{
    private readonly Dictionary<string, object?> _outputs = new(StringComparer.OrdinalIgnoreCase);

    internal WorkflowStepContext(
        WorkflowFlowSpec flow,
        WorkflowStepSpec step,
        WorkflowRunOptions options,
        WorkflowRunState state)
    {
        Flow = flow;
        Step = step;
        Options = options;
        RunState = state;
    }

    public WorkflowFlowSpec Flow { get; }
    public WorkflowStepSpec Step { get; }
    public object? HostContext => Options.HostContext;
    public WorkflowStepOutcome? LastOutcome => RunState.LastOutcome;
    public IDictionary<string, object?> State => RunState.State;
    public IReadOnlyDictionary<string, object?> Ports => RunState.Ports;
    public IReadOnlyDictionary<string, object?> Inputs => Options.Inputs ?? EmptyInputs;
    public bool IsCancellationRequested => RunState.CancellationToken.IsCancellationRequested;

    private static readonly IReadOnlyDictionary<string, object?> EmptyInputs =
        new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    internal WorkflowRunOptions Options { get; }
    internal WorkflowRunState RunState { get; }
    internal IReadOnlyDictionary<string, object?> Outputs => _outputs;

    public bool TryGetInput(string name, out object? value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            value = null;
            return false;
        }
        if (RunState.Ports.TryGetValue(name, out value)) return true;
        if (WorkflowValue.TryGetDictionaryValue(Inputs, name, out value)) return true;
        value = null;
        return false;
    }

    public T? GetInput<T>(string name, T? fallback = default)
    {
        if (!TryGetInput(name, out var value) || value is null) return fallback;
        if (value is T typed) return typed;
        try
        {
            return (T?)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
        }
        catch
        {
            return fallback;
        }
    }

    public string? GetString(string name, string? fallback = null)
        => TryGetInput(name, out var value) ? WorkflowValue.ToStringValue(value) ?? fallback : fallback;

    public bool GetBool(string name, bool fallback = false)
        => TryGetInput(name, out var value) ? WorkflowValue.ToBool(value) ?? fallback : fallback;

    public int? GetInt(string name)
        => TryGetInput(name, out var value) ? WorkflowValue.ToInt(value) : null;

    public void SetOutput(string name, object? value)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        _outputs[name.Trim()] = value;
    }

    public void SetState(string key, object? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        RunState.State[key] = value;
    }

    public bool TryGetState(string key, out object? value)
        => WorkflowValue.TryGetDictionaryValue(RunState.State, key, out value);
}

internal sealed class WorkflowRunState
{
    public WorkflowRunState(CancellationToken ct)
    {
        CancellationToken = ct;
    }

    public CancellationToken CancellationToken { get; }
    public Dictionary<string, object?> State { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, object?> Ports { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WorkflowStepTrace> Trace { get; } = new();
    public WorkflowStepOutcome? LastOutcome { get; set; }
    public WorkflowStepOutcome? Terminal { get; set; }
    public bool Halt { get; set; }
}

/// <summary>
/// 声明式工作流执行器（默认顺序执行后端）。路由命令/动作到 root/action flow，
/// 按声明执行条件、端口、超时、循环、失败短路/继续、早停与轨迹记录；不解释宿主响应结构。
/// </summary>
public sealed class DeclarativeWorkflowRuntime
{
    private readonly WorkflowCatalogSpec _catalog;
    private readonly WorkflowHandlerRegistry _handlers;

    private DeclarativeWorkflowRuntime(WorkflowCatalogSpec catalog, WorkflowHandlerRegistry handlers)
    {
        _catalog = catalog;
        _handlers = handlers;
    }

    public WorkflowCatalogSpec Catalog => _catalog;

    public WorkflowHandlerRegistry Handlers => _handlers;

    /// <summary>装配入口：先校验声明与 handler/predicate 绑定，任何漂移在此期失败。</summary>
    public static DeclarativeWorkflowRuntime Create(WorkflowCatalogSpec catalog, WorkflowHandlerRegistry handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        WorkflowCatalogValidator.ThrowIfInvalid(catalog, handlers);
        return new DeclarativeWorkflowRuntime(catalog, handlers);
    }

    public async Task<WorkflowRunResult> ExecuteAsync(
        string command,
        string? action = null,
        WorkflowRunOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new WorkflowRunOptions();
        var flow = ResolveFlow(command, action, out var errorCode, out var errorMessage);
        if (flow is null)
            return FailureResult(string.Empty, command, action, errorCode!, errorMessage!, options);
        return await ExecuteFlowCoreAsync(flow, options, ct).ConfigureAwait(false);
    }

    public async Task<WorkflowRunResult> ExecuteFlowAsync(
        string flowId,
        WorkflowRunOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new WorkflowRunOptions();
        var flow = _catalog.FindFlowById(flowId);
        if (flow is null)
            return FailureResult(flowId, string.Empty, null, "workflow_not_found",
                $"未找到声明式工作流：{flowId}", options);
        return await ExecuteFlowCoreAsync(flow, options, ct).ConfigureAwait(false);
    }

    public WorkflowRunResult ExecuteFlow(
        string flowId,
        WorkflowRunOptions? options = null,
        CancellationToken ct = default)
        => ExecuteFlowAsync(flowId, options, ct).GetAwaiter().GetResult();

    public WorkflowRunResult Execute(
        string command,
        string? action = null,
        WorkflowRunOptions? options = null,
        CancellationToken ct = default)
        => ExecuteAsync(command, action, options, ct).GetAwaiter().GetResult();

    public WorkflowFlowSpec? ResolveFlow(string command, string? action)
        => ResolveFlow(command, action, out _, out _);

    private WorkflowFlowSpec? ResolveFlow(string command, string? action, out string? errorCode, out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(command))
        {
            errorCode = "command_missing";
            errorMessage = "命令为空";
            return null;
        }

        var cmd = _catalog.FindCommand(command);
        if (cmd is not null)
        {
            if (cmd.ActionList.Count > 0)
            {
                var resolvedAction = string.IsNullOrWhiteSpace(action)
                    ? (cmd.DefaultAction ?? cmd.ActionList[0])
                    : action!.Trim();
                if (!cmd.ActionList.Contains(resolvedAction, StringComparer.OrdinalIgnoreCase))
                {
                    errorCode = "unknown_action";
                    errorMessage = $"未知动作：{resolvedAction}（允许 {string.Join("|", cmd.ActionList)}）";
                    return null;
                }
                var byRoute = FindFlowByRoute(cmd.Command, resolvedAction);
                if (byRoute is null)
                {
                    errorCode = "flow_not_found";
                    errorMessage = $"未找到动作流程：{cmd.Command}.{resolvedAction}";
                }
                return byRoute;
            }

            if (!string.IsNullOrWhiteSpace(action))
            {
                var byRoute = FindFlowByRoute(cmd.Command, action);
                if (byRoute is null)
                {
                    errorCode = "unknown_action";
                    errorMessage = $"未知动作：{action}";
                    return null;
                }
                return byRoute;
            }

            if (!string.IsNullOrWhiteSpace(cmd.RootFlowId))
            {
                var root = _catalog.FindFlowById(cmd.RootFlowId);
                if (root is not null) return root;
            }
            var rootFlow = FindFlowByRoute(cmd.Command, null);
            if (rootFlow is not null) return rootFlow;
            var anyFlow = _catalog.Flows.FirstOrDefault(f =>
                string.Equals(f.Command, cmd.Command, StringComparison.OrdinalIgnoreCase));
            if (anyFlow is not null) return anyFlow;
            errorCode = "flow_not_found";
            errorMessage = $"命令 {cmd.Command} 未找到流程声明";
            return null;
        }

        // 未声明命令元数据时允许按 flow id 直接寻址（兼容仅 [Flow] 声明的工作流）。
        if (!string.IsNullOrWhiteSpace(action))
        {
            var routeFlow = FindFlowByRoute(command, action);
            if (routeFlow is not null) return routeFlow;
            var dotFlow = _catalog.FindFlowById(command + "." + action)
                          ?? _catalog.FindFlowById(command + ":" + action);
            if (dotFlow is not null) return dotFlow;
            errorCode = "unknown_action";
            errorMessage = $"未知动作：{action}";
            return null;
        }

        var direct = _catalog.FindFlowById(command);
        if (direct is not null) return direct;
        var byCommand = _catalog.Flows.FirstOrDefault(f =>
            string.Equals(f.Command, command, StringComparison.OrdinalIgnoreCase));
        if (byCommand is not null) return byCommand;
        errorCode = "workflow_not_found";
        errorMessage = $"未找到声明式工作流：{command}";
        return null;
    }

    private WorkflowFlowSpec? FindFlowByRoute(string command, string? action)
        => _catalog.Flows.FirstOrDefault(f =>
            string.Equals(f.Command, command, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(f.Action ?? string.Empty, action ?? string.Empty, StringComparison.OrdinalIgnoreCase));

    private static WorkflowRunResult FailureResult(
        string flowId,
        string command,
        string? action,
        string errorCode,
        string errorMessage,
        WorkflowRunOptions? options)
    {
        var outcome = WorkflowStepOutcome.Fail(errorCode, errorMessage, statusCode: 1);
        return new WorkflowRunResult(flowId, command, action, false, outcome,
            Array.Empty<WorkflowStepTrace>(), new Dictionary<string, object?>(), false, errorMessage);
    }

    private const int MaxSubFlowDepth = 16;

    private async Task<WorkflowRunResult> ExecuteFlowCoreAsync(
        WorkflowFlowSpec flow,
        WorkflowRunOptions options,
        CancellationToken ct,
        int depth = 0)
    {
        if (depth > MaxSubFlowDepth)
        {
            return FailureResult(flow.FlowId, flow.Command, flow.Action, "flow_call_depth_exceeded",
                $"子流程嵌套过深（>{MaxSubFlowDepth}）：{flow.FlowId}", options);
        }

        var state = new WorkflowRunState(ct);
        var steps = flow.StepList;

        var startIndex = 0;
        if (!string.IsNullOrWhiteSpace(options.StepSelector))
        {
            startIndex = -1;
            for (var i = 0; i < steps.Count; i++)
            {
                if (string.Equals(steps[i].Name, options.StepSelector!.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    startIndex = i;
                    break;
                }
            }
            if (startIndex < 0)
            {
                var available = string.Join(",", steps.Select(s => s.Name));
                return FailureResult(flow.FlowId, flow.Command, flow.Action, "step_not_found",
                    $"起点选择器 '{options.StepSelector}' 未匹配任何步骤；可用步骤：{available}", options);
            }
            // 恢复点前置校验：被跳过的副作用步骤必须由宿主确认恢复状态；不可恢复则禁止跨过。
            for (var i = 0; i < startIndex; i++)
            {
                var skipped = steps[i];
                if (!skipped.SideEffect) continue;
                if (!skipped.Resumable)
                {
                    return FailureResult(flow.FlowId, flow.Command, flow.Action, "resume_not_allowed",
                        $"恢复起点跨过不可恢复副作用步骤：{skipped.Name}", options);
                }
                if (options.ResumeGuard is null || !options.ResumeGuard(skipped))
                {
                    return FailureResult(flow.FlowId, flow.Command, flow.Action, "resume_prerequisite_missing",
                        $"恢复前置状态缺失：{skipped.Name}", options);
                }
            }
        }

        var haltedEarly = false;
        var executedAny = false;
        var stop = false;
        for (var index = startIndex; index < steps.Count && !stop; index++)
        {
            var step = steps[index];
            if (state.Halt)
            {
                stop = true;
                break;
            }

            if (!EvaluateCondition(step, flow, options, state))
            {
                state.Trace.Add(new WorkflowStepTrace(step.Name, step.Handler, true, true, 0, 0,
                    state.LastOutcome?.Status ?? WorkflowOutcomeStatus.Succeeded));
                continue;
            }

            var iterations = step.LoopMaxIterations > 1 ? step.LoopMaxIterations : 1;
            for (var iteration = 0; iteration < iterations && !stop; iteration++)
            {
                if (state.Halt)
                {
                    stop = true;
                    break;
                }

                WorkflowStepOutcome outcome = WorkflowStepOutcome.Success();
                for (var attempt = 0; ; attempt++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        outcome = WorkflowStepOutcome.Cancelled();
                        state.LastOutcome = outcome;
                        state.Terminal = outcome;
                        state.Halt = true;
                        haltedEarly = true;
                        state.Trace.Add(new WorkflowStepTrace(step.Name, step.Handler, false, false, 1, 0,
                            WorkflowOutcomeStatus.Cancelled, outcome.ErrorCode));
                        stop = true;
                        break;
                    }

                    var sw = Stopwatch.StartNew();
                    executedAny = true;
                    using var timeoutCts = step.TimeoutMs > 0
                        ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                        : null;
                    if (timeoutCts is not null) timeoutCts.CancelAfter(step.TimeoutMs);
                    var attemptToken = timeoutCts?.Token ?? ct;
                    var stepContext = new WorkflowStepContext(flow, step, options, state);
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(step.SubFlowId))
                        {
                            outcome = await ExecuteSubFlowAttemptAsync(
                                flow, step, options, state, stepContext, attemptToken, depth).ConfigureAwait(false);
                        }
                        else if (!_handlers.TryGetHandler(step.Handler, out var handler) || handler is null)
                        {
                            outcome = WorkflowStepOutcome.Fail("handler_missing",
                                $"未注册 handler：{step.Handler}", statusCode: 1);
                        }
                        else
                        {
                            var pending = handler(stepContext, attemptToken).AsTask();
                            outcome = timeoutCts is null
                                ? await pending.ConfigureAwait(false)
                                : await pending.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                            outcome ??= WorkflowStepOutcome.Fail("handler_null_outcome",
                                $"handler 返回 null：{step.Handler}", statusCode: 1);
                        }
                        foreach (var pair in stepContext.Outputs)
                            state.Ports[pair.Key] = pair.Value;
                        if (options.HaltWhen?.Invoke(stepContext) == true)
                            outcome = outcome with { HaltAfter = true };
                    }
                    catch (OperationCanceledException)
                    {
                        var timedOut = timeoutCts is not null &&
                                       timeoutCts.IsCancellationRequested &&
                                       !ct.IsCancellationRequested;
                        outcome = timedOut
                            ? WorkflowStepOutcome.Timeout("timeout", $"步骤超时（{step.TimeoutMs}ms）：{step.Name}")
                            : WorkflowStepOutcome.Cancelled();
                    }
                    catch (TimeoutException)
                    {
                        outcome = WorkflowStepOutcome.Timeout("timeout", $"步骤超时（{step.TimeoutMs}ms）：{step.Name}");
                    }
                    catch (Exception ex)
                    {
                        outcome = WorkflowStepOutcome.Fail("internal_error", ex.Message, statusCode: 1, diagnostic: ex.ToString());
                    }
                    sw.Stop();

                    state.LastOutcome = outcome;
                    var attemptOk = outcome.IsSuccess && !outcome.IsCanceled && !outcome.IsTimedOut;
                    var exitCode = outcome.StatusCode ?? (attemptOk ? 0 : 1);
                    state.Trace.Add(new WorkflowStepTrace(
                        step.Name, string.IsNullOrWhiteSpace(step.SubFlowId) ? step.Handler : step.SubFlowId!,
                        attemptOk, false, exitCode, sw.ElapsedMilliseconds,
                        outcome.Status, outcome.ErrorCode));

                    if (!attemptOk && ShouldRetry(step, outcome, attempt))
                    {
                        if (step.RetryBackoffMs > 0)
                        {
                            try { await Task.Delay(step.RetryBackoffMs, ct).ConfigureAwait(false); }
                            catch (OperationCanceledException) { }
                        }
                        continue;
                    }
                    break;
                }

                if (stop) break;
                var ok = outcome.IsSuccess && !outcome.IsCanceled && !outcome.IsTimedOut;
                if (outcome.IsCanceled && ct.IsCancellationRequested)
                {
                    state.Halt = true;
                    state.Terminal = outcome;
                    haltedEarly = true;
                    stop = true;
                    break;
                }
                if (outcome.HaltAfter)
                {
                    state.Halt = true;
                    state.Terminal = outcome;
                    haltedEarly = true;
                    stop = true;
                    break;
                }
                if (!ok)
                {
                    var continueOnError = ResolveContinueOnError(step, options);
                    if (!continueOnError)
                    {
                        state.Halt = true;
                        state.Terminal = outcome;
                        stop = true;
                        break;
                    }
                }
            }
        }

        var terminal = state.Terminal
            ?? state.LastOutcome
            ?? (executedAny
                ? WorkflowStepOutcome.Fail("workflow_no_result", "workflow 无步骤结果", statusCode: 1)
                : WorkflowStepOutcome.Success());
        var success = terminal.IsSuccess && !terminal.IsCanceled && !terminal.IsTimedOut;

        var outputs = new Dictionary<string, object?>(state.Ports, StringComparer.OrdinalIgnoreCase);
        return new WorkflowRunResult(
            flow.FlowId, flow.Command, flow.Action, success, terminal,
            state.Trace.ToArray(), outputs, haltedEarly,
            success ? null : terminal.ErrorMessage);
    }

    private static bool ShouldRetry(WorkflowStepSpec step, WorkflowStepOutcome outcome, int attempt)
    {
        if (attempt >= step.RetryCount) return false;
        if (step.SideEffect) return false;
        if (outcome.IsCanceled) return false;
        var mode = string.IsNullOrWhiteSpace(step.RetryOn) ? "any" : step.RetryOn!.Trim().ToLowerInvariant();
        return mode switch
        {
            "timeout" => outcome.IsTimedOut,
            "failed" => !outcome.IsSuccess && !outcome.IsTimedOut && !outcome.IsCanceled,
            "transient" => outcome.Retryable,
            _ => !outcome.IsSuccess,
        };
    }

    private async Task<WorkflowStepOutcome> ExecuteSubFlowAttemptAsync(
        WorkflowFlowSpec parentFlow,
        WorkflowStepSpec step,
        WorkflowRunOptions options,
        WorkflowRunState parentState,
        WorkflowStepContext stepContext,
        CancellationToken ct,
        int depth)
    {
        var childFlow = _catalog.FindFlowById(step.SubFlowId);
        if (childFlow is null)
            return WorkflowStepOutcome.Fail("flow_call_missing",
                $"流程 {parentFlow.FlowId} 步骤 {step.Name} 引用未声明子流程：{step.SubFlowId}", statusCode: 1);

        var childInputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (options.Inputs is not null)
        {
            foreach (var pair in options.Inputs) childInputs[pair.Key] = pair.Value;
        }
        foreach (var pair in parentState.Ports) childInputs[pair.Key] = pair.Value;

        if (step.InBindings is { Count: > 0 })
        {
            foreach (var binding in step.InBindings)
            {
                var childPort = binding.Key;
                var parentSource = binding.Value;
                var value = ResolveParentValue(parentSource, options, parentState, stepContext);
                childInputs[childPort] = value;
            }
        }

        var childOptions = new WorkflowRunOptions
        {
            Inputs = childInputs,
            HostContext = options.HostContext,
            FieldAccessor = options.FieldAccessor,
            ResumeGuard = options.ResumeGuard,
        };
        var childRun = await ExecuteFlowCoreAsync(childFlow, childOptions, ct, depth + 1).ConfigureAwait(false);

        foreach (var childTrace in childRun.Trace)
        {
            if (childTrace.Skipped) continue;
            parentState.Trace.Add(childTrace with { Name = step.Name + "." + childTrace.Name });
        }

        if (step.OutBindings is { Count: > 0 })
        {
            foreach (var binding in step.OutBindings)
            {
                var parentPort = binding.Key;
                var childPort = binding.Value;
                object? value = null;
                if (childRun.Outputs.TryGetValue(childPort, out var portValue) && portValue is not null)
                    value = portValue;
                else if (WorkflowValue.TryGetField(childRun.Last.Value, childPort, out var fieldValue))
                    value = fieldValue;
                parentState.Ports[parentPort] = value;
            }
        }
        else
        {
            foreach (var pair in childRun.Outputs)
                parentState.Ports[pair.Key] = pair.Value;
        }

        if (!childRun.IsSuccess)
        {
            var last = childRun.Last;
            return new WorkflowStepOutcome
            {
                IsSuccess = false,
                IsCanceled = last.IsCanceled,
                IsTimedOut = last.IsTimedOut,
                ErrorCode = last.ErrorCode ?? "subflow_failed",
                ErrorMessage = last.ErrorMessage ?? $"子流程失败：{childFlow.FlowId}",
                Retryable = last.Retryable,
                Value = last.Value,
                HostPayload = last.HostPayload,
                StatusCode = last.StatusCode,
                Diagnostic = last.Diagnostic,
            };
        }
        return WorkflowStepOutcome.Success(childRun.Last.Value, childRun.Last.HostPayload, childRun.Last.StatusCode);
    }

    private static object? ResolveParentValue(
        string source,
        WorkflowRunOptions options,
        WorkflowRunState state,
        WorkflowStepContext stepContext)
    {
        if (state.Ports.TryGetValue(source, out var portValue)) return portValue;
        if (WorkflowValue.TryGetDictionaryValue(state.State, source, out var stateValue)) return stateValue;
        if (options.Inputs is not null && WorkflowValue.TryGetDictionaryValue(options.Inputs, source, out var inputValue))
            return inputValue;
        if (source.StartsWith("literal:", StringComparison.OrdinalIgnoreCase))
            return source["literal:".Length..];
        return null;
    }

    private static bool ResolveContinueOnError(WorkflowStepSpec step, WorkflowRunOptions options)
    {
        if (!string.IsNullOrWhiteSpace(step.OnError))
        {
            return step.OnError.Trim().ToLowerInvariant() switch
            {
                "continue" => true,
                "fail" or "halt" => false,
                _ => !step.AbortOnFailure,
            };
        }
        if (options.ContinueOnFailure) return true;
        return !step.AbortOnFailure;
    }

    private bool EvaluateCondition(
        WorkflowStepSpec step,
        WorkflowFlowSpec flow,
        WorkflowRunOptions options,
        WorkflowRunState state)
    {
        if (!string.IsNullOrWhiteSpace(step.WhenArg))
        {
            if (options.Inputs is null) return false;
            if (!WorkflowValue.TryGetDictionaryValue(options.Inputs, step.WhenArg!, out var argValue))
                return false;
            return WorkflowValue.ToBool(argValue) ?? false;
        }

        if (!string.IsNullOrWhiteSpace(step.WhenResult))
        {
            var last = state.LastOutcome;
            if (last is null) return false;
            var expected = step.WhenResult!.Trim().ToLowerInvariant();
            return expected switch
            {
                "any" => true,
                "ok" or "succeeded" or "success" => last.Status == WorkflowOutcomeStatus.Succeeded,
                "failed" or "fail" => last.Status == WorkflowOutcomeStatus.Failed,
                "canceled" or "cancelled" => last.Status == WorkflowOutcomeStatus.Cancelled,
                "timed_out" or "timeout" => last.Status == WorkflowOutcomeStatus.TimedOut,
                _ => false,
            };
        }

        if (!string.IsNullOrWhiteSpace(step.WhenField))
        {
            var source = state.LastOutcome?.Value ?? state.LastOutcome?.HostPayload;
            bool found;
            object? fieldValue;
            if (options.FieldAccessor is not null)
            {
                fieldValue = options.FieldAccessor(source, step.WhenField!);
                found = fieldValue is not null;
            }
            else
            {
                found = WorkflowValue.TryGetField(source, step.WhenField!, out fieldValue);
            }
            var op = string.IsNullOrWhiteSpace(step.WhenOp) ? "eq" : step.WhenOp!.Trim().ToLowerInvariant();
            return WorkflowValue.EvaluateFieldOp(op, found, fieldValue, step.WhenValue);
        }

        if (!string.IsNullOrWhiteSpace(step.WhenPredicate))
        {
            if (!_handlers.TryGetPredicate(step.WhenPredicate, out var predicate) || predicate is null)
                return false;
            var ctx = new WorkflowStepContext(flow, step, options, state);
            return predicate(ctx);
        }

        return true;
    }
}

internal static class WorkflowValue
{
    public static bool TryGetDictionaryValue(
        IEnumerable<KeyValuePair<string, object?>> entries, string key, out object? value)
    {
        foreach (var pair in entries)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    public static bool TryGetField(object? source, string field, out object? value)
    {
        value = null;
        if (source is null) return false;
        if (source is IReadOnlyDictionary<string, object?> ro) return TryGetDictionaryValue(ro, field, out value);
        if (source is IDictionary<string, object?> d) return TryGetDictionaryValue(d, field, out value);
        if (source is IDictionary nonGeneric)
        {
            foreach (DictionaryEntry entry in nonGeneric)
            {
                if (entry.Key is string key && string.Equals(key, field, StringComparison.OrdinalIgnoreCase))
                {
                    value = entry.Value;
                    return true;
                }
            }
        }
        if (source is JsonElement element)
            return TryGetJsonElementField(element, field, out value);
        if (source is JsonNode node)
            return TryGetJsonNodeField(node, field, out value);

        var property = source.GetType().GetProperty(field,
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (property is null) return false;
        value = property.GetValue(source);
        return true;
    }

    private static bool TryGetJsonElementField(JsonElement element, string field, out object? value)
    {
        value = null;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var prop in element.EnumerateObject())
        {
            if (!string.Equals(prop.Name, field, StringComparison.OrdinalIgnoreCase)) continue;
            value = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => prop.Value.TryGetInt64(out var l) ? l : prop.Value.GetDouble(),
                JsonValueKind.Null => null,
                _ => prop.Value.GetRawText(),
            };
            return true;
        }
        return false;
    }

    private static bool TryGetJsonNodeField(JsonNode node, string field, out object? value)
    {
        value = null;
        if (node is not JsonObject obj) return false;
        foreach (var pair in obj)
        {
            if (!string.Equals(pair.Key, field, StringComparison.OrdinalIgnoreCase)) continue;
            value = pair.Value is JsonValue v
                ? (v.TryGetValue<string>(out var s) ? s
                    : v.TryGetValue<bool>(out var b) ? b
                    : v.TryGetValue<long>(out var l) ? l
                    : v.TryGetValue<double>(out var dbl) ? dbl
                    : v.ToJsonString())
                : pair.Value?.ToJsonString();
            return true;
        }
        return false;
    }

    public static string? ToStringValue(object? value)
    {
        if (value is null) return null;
        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => element.GetRawText(),
            };
        }
        if (value is JsonValue node)
        {
            if (node.TryGetValue<string>(out var s)) return s;
            if (node.TryGetValue<bool>(out var b)) return b ? "true" : "false";
            return node.ToJsonString();
        }
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public static bool? ToBool(object? value)
    {
        if (value is null) return null;
        if (value is bool b) return b;
        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(element.GetString(), out var parsed) => parsed,
                JsonValueKind.Number when element.TryGetInt32(out var n) => n != 0,
                _ => null,
            };
        }
        if (value is JsonValue node && node.TryGetValue<bool>(out b)) return b;
        if (value is string text)
        {
            if (bool.TryParse(text, out var parsed)) return parsed;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n != 0;
            return null;
        }
        if (value is int i) return i != 0;
        if (value is long l) return l != 0;
        return null;
    }

    public static int? ToInt(object? value)
    {
        if (value is null) return null;
        if (value is int i) return i;
        if (value is long l) return (int)l;
        if (value is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var n)) return n;
            if (element.ValueKind == JsonValueKind.String &&
                int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
            return null;
        }
        var text = ToStringValue(value);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    public static bool EvaluateFieldOp(string op, bool found, object? value, string? expected)
    {
        switch (op)
        {
            case "exists": return found && value is not null;
            case "not_exists": return !found || value is null;
        }
        if (!found) return false;

        switch (op)
        {
            case "eq": return ValuesEqual(value, expected);
            case "ne": return !ValuesEqual(value, expected);
            case "in":
                return SplitList(expected).Any(item => ValuesEqual(value, item));
            case "contains":
            {
                if (value is string text)
                    return text.Contains(expected ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                if (value is IEnumerable enumerable and not string)
                {
                    foreach (var item in enumerable)
                        if (ValuesEqual(item, expected)) return true;
                }
                return false;
            }
            case "gt": return Compare(value, expected) > 0;
            case "ge": return Compare(value, expected) >= 0;
            case "lt": return Compare(value, expected) < 0;
            case "le": return Compare(value, expected) <= 0;
            default: return false;
        }
    }

    private static IEnumerable<string> SplitList(string? expected)
        => string.IsNullOrWhiteSpace(expected)
            ? Array.Empty<string>()
            : expected!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool ValuesEqual(object? value, string? expected)
    {
        var text = ToStringValue(value) ?? string.Empty;
        return string.Equals(text, expected ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static int Compare(object? value, string? expected)
    {
        if (TryDecimal(value, out var left) && TryDecimal(expected, out var right))
            return left.CompareTo(right);
        return string.Compare(ToStringValue(value) ?? string.Empty, expected ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryDecimal(object? value, out decimal result)
    {
        result = 0;
        if (value is null) return false;
        if (value is decimal d) { result = d; return true; }
        if (value is int i) { result = i; return true; }
        if (value is long l) { result = l; return true; }
        if (value is double dbl) { result = (decimal)dbl; return true; }
        if (value is JsonElement element && element.ValueKind == JsonValueKind.Number)
            return element.TryGetDecimal(out result);
        return decimal.TryParse(ToStringValue(value), NumberStyles.Number, CultureInfo.InvariantCulture, out result);
    }
}

internal static class WorkflowRunStateExtensions
{
    public static bool TerminalIsFailure(this WorkflowRunState state)
        => state.Terminal is not null &&
           (!state.Terminal.IsSuccess || state.Terminal.IsCanceled || state.Terminal.IsTimedOut);
}
