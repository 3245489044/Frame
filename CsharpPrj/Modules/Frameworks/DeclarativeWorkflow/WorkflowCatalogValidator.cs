using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.DeclarativeWorkflow;

/// <summary>声明目录与注册表交叉校验（装配期失败优先于运行期报错）。</summary>
public static class WorkflowCatalogValidator
{
    private static readonly HashSet<string> AllowedResultStates = new(StringComparer.OrdinalIgnoreCase)
    {
        "ok", "succeeded", "success", "failed", "fail", "canceled", "cancelled", "timed_out", "timeout", "any",
    };

    private static readonly HashSet<string> AllowedFieldOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "eq", "ne", "in", "contains", "exists", "not_exists", "gt", "ge", "lt", "le",
    };

    private static readonly HashSet<string> AllowedErrorPolicies = new(StringComparer.OrdinalIgnoreCase)
    {
        "fail", "continue", "halt",
    };

    private static readonly HashSet<string> AllowedRetryOn = new(StringComparer.OrdinalIgnoreCase)
    {
        "any", "failed", "timeout", "transient",
    };

    public static IReadOnlyList<WorkflowDiagnostic> Validate(WorkflowCatalogSpec? catalog)
    {
        var errors = new List<WorkflowDiagnostic>();
        if (catalog is null)
        {
            errors.Add(new WorkflowDiagnostic("workflow_catalog_null", "工作流目录为空"));
            return errors;
        }

        if (string.IsNullOrWhiteSpace(catalog.Id))
            errors.Add(new WorkflowDiagnostic("workflow_id_empty", "工作流目录 id 为空"));

        foreach (var d in catalog.DiagnosticList.Where(d => d.IsError))
            errors.Add(d);

        var commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in catalog.Commands)
        {
            if (string.IsNullOrWhiteSpace(command.Command))
                errors.Add(new WorkflowDiagnostic("command_empty", "命令声明缺少 command"));
            else if (!commands.Add(command.Command))
                errors.Add(new WorkflowDiagnostic("command_duplicate", $"命令重复声明：{command.Command}"));

            if (command.Actions is { Count: > 0 })
            {
                var actions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var action in command.Actions)
                {
                    if (string.IsNullOrWhiteSpace(action))
                        errors.Add(new WorkflowDiagnostic("action_empty", $"命令 {command.Command} 含空动作"));
                    else if (!actions.Add(action))
                        errors.Add(new WorkflowDiagnostic("action_duplicate", $"命令 {command.Command} 动作重复：{action}"));
                }
                if (!string.IsNullOrWhiteSpace(command.DefaultAction) && !actions.Contains(command.DefaultAction))
                    errors.Add(new WorkflowDiagnostic("default_action_unknown",
                        $"命令 {command.Command} 默认动作 {command.DefaultAction} 不在 actions 中"));
            }
        }

        var flowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flow in catalog.Flows)
        {
            if (string.IsNullOrWhiteSpace(flow.FlowId))
            {
                errors.Add(new WorkflowDiagnostic("flow_id_empty", "流程缺少 flowId"));
                continue;
            }
            if (!flowIds.Add(flow.FlowId))
                errors.Add(new WorkflowDiagnostic("flow_duplicate", $"流程重复声明：{flow.FlowId}"));
            if (string.IsNullOrWhiteSpace(flow.Command))
                errors.Add(new WorkflowDiagnostic("flow_command_empty", $"流程 {flow.FlowId} 缺少 command 归属"));

            var routeKey = $"{flow.Command}::{flow.Action ?? string.Empty}";
            if (!routes.Add(routeKey))
                errors.Add(new WorkflowDiagnostic("flow_route_duplicate",
                    $"命令/动作路由重复：{flow.Command} / {(string.IsNullOrWhiteSpace(flow.Action) ? "(root)" : flow.Action)}"));

            if (flow.StepList.Count == 0)
                errors.Add(new WorkflowDiagnostic("flow_steps_empty", $"流程 {flow.FlowId} 未声明步骤"));

            var stepNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var step in flow.StepList)
            {
                if (string.IsNullOrWhiteSpace(step.Name))
                    errors.Add(new WorkflowDiagnostic("step_name_empty", $"流程 {flow.FlowId} 含空步骤名"));
                else if (!stepNames.Add(step.Name))
                    errors.Add(new WorkflowDiagnostic("step_duplicate", $"流程 {flow.FlowId} 步骤重复：{step.Name}"));
                if (string.IsNullOrWhiteSpace(step.SubFlowId) && string.IsNullOrWhiteSpace(step.Handler))
                    errors.Add(new WorkflowDiagnostic("step_handler_empty", $"流程 {flow.FlowId} 步骤 {step.Name} 缺少 handler"));
                if (step.TimeoutMs < 0)
                    errors.Add(new WorkflowDiagnostic("step_timeout_negative", $"流程 {flow.FlowId} 步骤 {step.Name} timeoutMs 为负"));
                if (step.LoopMaxIterations < 0)
                    errors.Add(new WorkflowDiagnostic("step_loop_negative", $"流程 {flow.FlowId} 步骤 {step.Name} loopMaxIterations 为负"));
                if (!string.IsNullOrWhiteSpace(step.WhenResult) && !AllowedResultStates.Contains(step.WhenResult!.Trim()))
                    errors.Add(new WorkflowDiagnostic("step_condition_result_invalid",
                        $"流程 {flow.FlowId} 步骤 {step.Name} when_result 非法：{step.WhenResult}"));
                if (!string.IsNullOrWhiteSpace(step.WhenOp) && !AllowedFieldOps.Contains(step.WhenOp!.Trim()))
                    errors.Add(new WorkflowDiagnostic("step_condition_op_invalid",
                        $"流程 {flow.FlowId} 步骤 {step.Name} when_op 非法：{step.WhenOp}"));
                if (!string.IsNullOrWhiteSpace(step.OnError) && !AllowedErrorPolicies.Contains(step.OnError!.Trim()))
                    errors.Add(new WorkflowDiagnostic("step_on_error_invalid",
                        $"流程 {flow.FlowId} 步骤 {step.Name} on_error 非法：{step.OnError}"));
                if (step.RetryCount < 0)
                    errors.Add(new WorkflowDiagnostic("step_retry_negative", $"流程 {flow.FlowId} 步骤 {step.Name} retry 为负"));
                if (step.RetryBackoffMs < 0)
                    errors.Add(new WorkflowDiagnostic("step_retry_backoff_negative",
                        $"流程 {flow.FlowId} 步骤 {step.Name} retryBackoffMs 为负"));
                if (step.RetryCount > 0 && step.SideEffect)
                    errors.Add(new WorkflowDiagnostic("step_retry_side_effect",
                        $"流程 {flow.FlowId} 步骤 {step.Name} 为副作用步骤，禁止自动重试"));
                if (!string.IsNullOrWhiteSpace(step.RetryOn) && !AllowedRetryOn.Contains(step.RetryOn!.Trim()))
                    errors.Add(new WorkflowDiagnostic("step_retry_on_invalid",
                        $"流程 {flow.FlowId} 步骤 {step.Name} retry_on 非法：{step.RetryOn}"));

                var whenCount = new[]
                {
                    !string.IsNullOrWhiteSpace(step.WhenArg),
                    !string.IsNullOrWhiteSpace(step.WhenResult),
                    !string.IsNullOrWhiteSpace(step.WhenField),
                    !string.IsNullOrWhiteSpace(step.WhenPredicate),
                }.Count(x => x);
                if (whenCount > 1)
                    errors.Add(new WorkflowDiagnostic("step_condition_ambiguous",
                        $"流程 {flow.FlowId} 步骤 {step.Name} 同时声明多个条件载体（只允许一个）"));
            }
        }

        // 子流程引用存在性 + 环检测（声明面必须可静态闭合）。
        foreach (var flow in catalog.Flows)
        {
            foreach (var step in flow.StepList.Where(s => !string.IsNullOrWhiteSpace(s.SubFlowId)))
            {
                if (!flowIds.Contains(step.SubFlowId!))
                    errors.Add(new WorkflowDiagnostic("flow_call_missing",
                        $"流程 {flow.FlowId} 步骤 {step.Name} 引用未声明子流程：{step.SubFlowId}"));
                if (string.Equals(step.SubFlowId, flow.FlowId, StringComparison.OrdinalIgnoreCase))
                    errors.Add(new WorkflowDiagnostic("flow_call_cycle",
                        $"流程 {flow.FlowId} 步骤 {step.Name} 自引用子流程"));
            }
        }
        DetectSubFlowCycles(catalog, errors);

        // 命令声明了动作集合时，每个动作必须有对应流程；根流程/动作流程必须在声明里。
        foreach (var command in catalog.Commands.Where(c => c.Actions is { Count: > 0 }))
        {
            foreach (var action in command.ActionList)
            {
                if (!catalog.Flows.Any(f =>
                        string.Equals(f.Command, command.Command, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(f.Action, action, StringComparison.OrdinalIgnoreCase)))
                {
                    errors.Add(new WorkflowDiagnostic("flow_action_missing",
                        $"命令 {command.Command} 的动作 {action} 缺少流程声明"));
                }
            }
            if (!string.IsNullOrWhiteSpace(command.RootFlowId) &&
                catalog.Flows.All(f => !string.Equals(f.FlowId, command.RootFlowId, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add(new WorkflowDiagnostic("flow_root_missing",
                    $"命令 {command.Command} 根流程不存在：{command.RootFlowId}"));
            }
        }

        return errors;
    }

    public static IReadOnlyList<WorkflowDiagnostic> Validate(
        WorkflowCatalogSpec? catalog,
        WorkflowHandlerRegistry? handlers)
    {
        var errors = new List<WorkflowDiagnostic>(Validate(catalog));
        if (catalog is null || handlers is null) return errors;

        foreach (var flow in catalog.Flows)
        {
            foreach (var step in flow.StepList)
            {
                if (string.IsNullOrWhiteSpace(step.SubFlowId) &&
                    !string.IsNullOrWhiteSpace(step.Handler) &&
                    !handlers.TryGetHandler(step.Handler, out _))
                {
                    errors.Add(new WorkflowDiagnostic("handler_missing",
                        $"流程 {flow.FlowId} 步骤 {step.Name} 引用了未注册 handler：{step.Handler}"));
                }
                if (!string.IsNullOrWhiteSpace(step.WhenPredicate) &&
                    !handlers.TryGetPredicate(step.WhenPredicate, out _))
                {
                    errors.Add(new WorkflowDiagnostic("predicate_missing",
                        $"流程 {flow.FlowId} 步骤 {step.Name} 引用了未注册 predicate：{step.WhenPredicate}"));
                }
            }
        }
        return errors;
    }

    private static void DetectSubFlowCycles(WorkflowCatalogSpec catalog, List<WorkflowDiagnostic> errors)
    {
        var children = catalog.Flows
            .GroupBy(f => f.FlowId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.SelectMany(f => f.StepList)
                    .Where(s => !string.IsNullOrWhiteSpace(s.SubFlowId))
                    .Select(s => s.SubFlowId!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var flowId in children.Keys.ToList())
        {
            if (!state.ContainsKey(flowId)) Visit(flowId, children, state, errors, new Stack<string>());
        }
    }

    private static void Visit(
        string flowId,
        Dictionary<string, List<string>> children,
        Dictionary<string, int> state,
        List<WorkflowDiagnostic> errors,
        Stack<string> path)
    {
        state[flowId] = 1;
        path.Push(flowId);
        if (children.TryGetValue(flowId, out var next))
        {
            foreach (var child in next)
            {
                if (!state.TryGetValue(child, out var childState))
                {
                    Visit(child, children, state, errors, path);
                }
                else if (childState == 1)
                {
                    var cycle = string.Join(" -> ", path.Reverse().SkipWhile(x => !string.Equals(x, child, StringComparison.OrdinalIgnoreCase)).Append(child));
                    errors.Add(new WorkflowDiagnostic("flow_call_cycle", $"子流程存在环：{cycle}"));
                }
            }
        }
        path.Pop();
        state[flowId] = 2;
    }

    public static void ThrowIfInvalid(WorkflowCatalogSpec? catalog, WorkflowHandlerRegistry? handlers = null)
    {
        var errors = Validate(catalog, handlers);
        if (errors.Count == 0) return;
        throw new InvalidOperationException(
            "声明式工作流装配失败：" + string.Join("; ", errors.Select(e =>
                string.IsNullOrWhiteSpace(e.SourceFile)
                    ? $"[{e.Code}] {e.Message}"
                    : $"[{e.Code}] {e.SourceFile}:{e.LineNumber} {e.Message}")));
    }
}
