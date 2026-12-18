using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Modules.Frameworks.DeclarativeWorkflow;
using Plate.DslMethod;
using Plate.DslMethod.Model;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Adapters.Workflow;

/// <summary>
/// 把 Ushar 声明投影为宿主无关的 <see cref="WorkflowCatalogSpec"/>。
/// <para>
/// 约定：
/// - <c>[Flow]</c> 是流程声明；额外字段 <c>command=</c>/<c>action=</c> 指定路由，
///   缺省按 FlowId（含 <c>.</c> 时拆为 command.action，否则 command=FlowId/根流程）推导；
/// - <c>[Node] fn=</c> 绑定原子 handler，字段映射：abort/when_arg/when_result/when_field/
///   when_op/when_value/when_predicate/timeout_ms/loop_max/inports/outports/on_error/side_effect/resumable；
/// - 命令元数据（description/schema/requires_paths/default_action/actions/action_arguments/prerequisites）
///   可由任意同命令 flow 的字段承载并合并；
/// - 编译诊断（含文件/行号）原样投影到 Catalog diagnostics，不吞错。
/// </para>
/// </summary>
public static class UsharpWorkflowProjector
{
    public static WorkflowCatalogSpec ProjectFile(string path, string? catalogId = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("Ushar 声明文件不存在", path);
        return Project(File.ReadAllText(path), path, catalogId);
    }

    public static WorkflowCatalogSpec Project(string source, string sourcePath = "inline.ushar", string? catalogId = null)
        => Project(UsharpCompilation.Compile(new[] { (sourcePath, source) }), catalogId);

    public static WorkflowCatalogSpec ProjectSources(
        IEnumerable<(string Path, string Text)> sources, string? catalogId = null)
        => Project(UsharpCompilation.Compile(sources), catalogId);

    public static WorkflowCatalogSpec Project(UsharpCompilation compilation, string? catalogId = null)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<WorkflowDiagnostic>();
        foreach (var d in compilation.Diagnostics)
        {
            diagnostics.Add(new WorkflowDiagnostic(
                "usharp:" + d.Code, d.Message, d.SourceFile, d.LineNumber,
                d.Severity == UsharpSeverity.Error));
        }

        var nodesByFile = new Dictionary<(string File, string Name), DslDeclaration>();
        var nodesGlobal = new Dictionary<string, DslDeclaration>(StringComparer.Ordinal);
        foreach (var decl in compilation.Declarations.OfKind(DslSymbolKind.Node))
        {
            if (string.IsNullOrWhiteSpace(decl.Name)) continue;
            nodesByFile[(decl.SourceFile, decl.Name)] = decl;
            nodesGlobal.TryAdd(decl.Name, decl);
        }

        var rawByFlow = new Dictionary<string, DslDeclaration>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in compilation.Declarations.OfKind(DslSymbolKind.Flow))
        {
            if (!string.IsNullOrWhiteSpace(raw.Name))
                rawByFlow.TryAdd(raw.Name, raw);
        }

        var callsByHost = new Dictionary<(string Flow, string Node), UsharpCallDecl>();
        foreach (var doc in compilation.Documents)
        {
            foreach (var call in UsharpSyntaxProjector.Calls(doc))
            {
                if (string.IsNullOrWhiteSpace(call.FlowId) || string.IsNullOrWhiteSpace(call.Node)) continue;
                var key = (call.FlowId.Trim(), call.Node.Trim());
                if (callsByHost.TryGetValue(key, out var existing))
                {
                    // 同一宿主节点多次 [Call]：保留首条目标，合并映射。
                    var mergedIn = new Dictionary<string, string>(existing.InBindings, StringComparer.Ordinal);
                    foreach (var pair in call.InBindings) mergedIn[pair.Key] = pair.Value;
                    var mergedOut = new Dictionary<string, string>(existing.OutBindings, StringComparer.Ordinal);
                    foreach (var pair in call.OutBindings) mergedOut[pair.Key] = pair.Value;
                    callsByHost[key] = existing with { InBindings = mergedIn, OutBindings = mergedOut };
                }
                else
                {
                    callsByHost[key] = call;
                }
            }
        }

        var flows = new List<WorkflowFlowSpec>();
        var commandBuilders = new Dictionary<string, CommandBuilder>(StringComparer.OrdinalIgnoreCase);

        foreach (var flowDecl in compilation.Flows)
        {
            rawByFlow.TryGetValue(flowDecl.FlowId, out var raw);
            var commandField = raw?.Field("command")?.Trim() ?? string.Empty;
            var actionField = raw?.Field("action")?.Trim() ?? string.Empty;

            string command;
            string? action;
            if (!string.IsNullOrWhiteSpace(commandField))
            {
                command = commandField;
                if (!string.IsNullOrWhiteSpace(actionField))
                    action = actionField;
                else if (flowDecl.FlowId.StartsWith(command + ".", StringComparison.OrdinalIgnoreCase))
                    action = flowDecl.FlowId[(command.Length + 1)..];
                else
                    action = null;
            }
            else if (flowDecl.FlowId.Contains('.'))
            {
                var dot = flowDecl.FlowId.IndexOf('.');
                command = flowDecl.FlowId[..dot];
                action = string.IsNullOrWhiteSpace(actionField) ? flowDecl.FlowId[(dot + 1)..] : actionField;
            }
            else
            {
                command = flowDecl.FlowId;
                action = string.IsNullOrWhiteSpace(actionField) ? null : actionField;
            }

            var steps = new List<WorkflowStepSpec>(flowDecl.Steps.Count);
            foreach (var step in flowDecl.Steps)
            {
                if (!nodesByFile.TryGetValue((flowDecl.SourceFile, step.Key), out var node) &&
                    !nodesGlobal.TryGetValue(step.Key, out node))
                {
                    diagnostics.Add(new WorkflowDiagnostic(
                        "workflow_node_missing",
                        $"流程 {flowDecl.FlowId} 步骤 {step.Key} 缺少 [Node] 声明",
                        flowDecl.SourceFile, step.LineNumber > 0 ? step.LineNumber : flowDecl.LineNumber));
                    continue;
                }

                var fn = node.Field("fn");
                var handler = string.IsNullOrWhiteSpace(fn) ? node.Name : fn.Trim();
                UsharpCallDecl? call = null;
                callsByHost.TryGetValue((flowDecl.FlowId.Trim(), step.Key.Trim()), out call);
                var subFlowId = !string.IsNullOrWhiteSpace(step.SubFlow)
                    ? step.SubFlow!.Trim()
                    : (call is not null && !string.IsNullOrWhiteSpace(call.ChildFlowId) ? call.ChildFlowId.Trim() : null);
                steps.Add(new WorkflowStepSpec(
                    Name: step.Key,
                    Handler: handler,
                    AbortOnFailure: ReadBool(node, "abort", true),
                    WhenArg: ReadText(node, "when_arg"),
                    WhenResult: ReadText(node, "when_result"),
                    WhenField: ReadText(node, "when_field"),
                    WhenOp: ReadText(node, "when_op"),
                    WhenValue: ReadText(node, "when_value"),
                    WhenPredicate: ReadText(node, "when_predicate"),
                    TimeoutMs: ReadInt(node, "timeout_ms", 0),
                    LoopMaxIterations: ReadInt(node, "loop_max", 0),
                    InPorts: ReadList(node, "inports"),
                    OutPorts: ReadList(node, "outports"),
                    OnError: ReadText(node, "on_error"),
                    SideEffect: ReadBool(node, "side_effect", false),
                    Resumable: ReadBool(node, "resumable", false),
                    SubFlowId: subFlowId,
                    InBindings: call is { InBindings.Count: > 0 } ? new Dictionary<string, string>(call.InBindings, StringComparer.Ordinal) : null,
                    OutBindings: call is { OutBindings.Count: > 0 } ? new Dictionary<string, string>(call.OutBindings, StringComparer.Ordinal) : null,
                    RetryCount: ReadInt(node, "retry", 0),
                    RetryBackoffMs: ReadInt(node, "retry_backoff_ms", 0),
                    RetryOn: ReadText(node, "retry_on")));
            }

            var outputMapping = ReadOutputMapping(raw);
            var description = ReadText(raw, "description");
            var isRoot = string.IsNullOrWhiteSpace(action);
            flows.Add(new WorkflowFlowSpec(
                flowDecl.FlowId,
                command,
                action,
                description,
                steps,
                outputMapping,
                isRoot));

            if (!ReadBool(raw, "helper", false))
            {
                var builder = GetBuilder(commandBuilders, command);
                builder.MergeRaw(raw);
                if (isRoot && string.IsNullOrWhiteSpace(builder.RootFlowId))
                    builder.RootFlowId = flowDecl.FlowId;
                if (!isRoot && !string.IsNullOrWhiteSpace(action) && builder.ExplicitActions.Count == 0)
                    builder.DiscoveredActions.Add(action);
                if (builder.Description.Length == 0 && !string.IsNullOrWhiteSpace(description))
                    builder.Description = description;
            }
        }

        var commands = new List<WorkflowCommandSpec>();
        foreach (var builder in commandBuilders.Values.OrderBy(b => b.Command, StringComparer.OrdinalIgnoreCase))
        {
            var actions = builder.ExplicitActions.Count > 0
                ? builder.ExplicitActions.ToArray()
                : builder.DiscoveredActions.ToArray();
            commands.Add(new WorkflowCommandSpec(
                builder.Command,
                builder.Description,
                builder.Schema,
                builder.RequiresPaths,
                builder.DefaultAction,
                actions,
                builder.ActionArguments,
                builder.Prerequisites,
                builder.RootFlowId));
        }

        return new WorkflowCatalogSpec(
            string.IsNullOrWhiteSpace(catalogId) ? compilation.Flows.FirstOrDefault()?.FlowId ?? "ushar-workflow" : catalogId!,
            commands,
            flows,
            diagnostics);
    }

    private static CommandBuilder GetBuilder(Dictionary<string, CommandBuilder> builders, string command)
    {
        if (!builders.TryGetValue(command, out var builder))
        {
            builder = new CommandBuilder(command);
            builders[command] = builder;
        }
        return builder;
    }

    private static string? ReadText(DslDeclaration? decl, string field)
    {
        if (decl is null) return null;
        var raw = decl.Field(field);
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static int ReadInt(DslDeclaration decl, string field, int fallback)
    {
        var raw = decl.Field(field);
        return int.TryParse(raw?.Trim(), out var value) ? value : fallback;
    }

    private static bool ReadBool(DslDeclaration decl, string field, bool fallback)
    {
        var raw = decl.Field(field);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return raw.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "yes" => true,
            "false" or "0" or "no" => false,
            _ => fallback,
        };
    }

    private static IReadOnlyList<string>? ReadList(DslDeclaration? decl, string field)
    {
        if (decl is null) return null;
        var raw = decl.Field(field);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var items = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return items.Length == 0 ? null : items;
    }

    private static IReadOnlyDictionary<string, string>? ReadOutputMapping(DslDeclaration? decl)
    {
        if (decl is null) return null;
        var raw = decl.Field("output_mapping");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var segment in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = segment.IndexOf('=');
            if (eq <= 0 || eq >= segment.Length - 1) continue;
            map[segment[..eq].Trim()] = segment[(eq + 1)..].Trim();
        }
        return map.Count == 0 ? null : map;
    }

    private sealed class CommandBuilder
    {
        public CommandBuilder(string command)
        {
            Command = command;
        }

        public string Command { get; }
        public string Description { get; set; } = string.Empty;
        public string? Schema { get; set; }
        public bool RequiresPaths { get; set; } = true;
        public string? DefaultAction { get; set; }
        public List<string> ExplicitActions { get; } = new();
        public List<string> DiscoveredActions { get; } = new();
        public IReadOnlyList<string>? ActionArguments { get; set; }
        public IReadOnlyList<string>? Prerequisites { get; set; }
        public string? RootFlowId { get; set; }

        public void MergeRaw(DslDeclaration? raw)
        {
            if (raw is null) return;
            var description = raw.Field("description");
            if (Description.Length == 0 && !string.IsNullOrWhiteSpace(description))
                Description = description.Trim();
            var schema = raw.Field("schema");
            if (string.IsNullOrWhiteSpace(Schema) && !string.IsNullOrWhiteSpace(schema))
                Schema = schema.Trim();
            if (raw.HasField("requires_paths"))
                RequiresPaths = ReadBool(raw, "requires_paths", true);
            var defaultAction = raw.Field("default_action");
            if (string.IsNullOrWhiteSpace(DefaultAction) && !string.IsNullOrWhiteSpace(defaultAction))
                DefaultAction = defaultAction.Trim();
            var actions = ReadList(raw, "actions");
            if (actions is { Count: > 0 } && ExplicitActions.Count == 0)
                ExplicitActions.AddRange(actions);
            var actionArgs = ReadList(raw, "action_arguments");
            if (actionArgs is { Count: > 0 } && ActionArguments is null)
                ActionArguments = actionArgs;
            var prereq = ReadList(raw, "prerequisites");
            if (prereq is { Count: > 0 } && Prerequisites is null)
                Prerequisites = prereq;
        }
    }
}
