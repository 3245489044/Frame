using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Share.LogicComposition.Conversion.Models;
using Share.LogicComposition.Conversion.Validation;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// 规则 ⑪：状态机声明闸A（<c>[Machine]</c>）—— <c>US1201</c>–<c>US1209</c>。
/// <para>
/// 判据载体 = 声明面结构事实（词元空间、迁移表、字段名、声明索引），不读执行者叙述；
/// 迁移裁决/运行语义归 <c>BasicMethod.StateMachine.Hierarchy</c>（本规则只校验声明）。
/// </para>
/// </summary>
internal sealed class MachineGateRule : IGateRule<UsharpGateModel>
{
    private static readonly Regex MachineIdPattern = new(
        @"^agent\.[a-z0-9-]+\.[a-z0-9-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string Name => "usharp.machine";

    public void Check(UsharpGateModel model, IConversionDiagnosticSink sink)
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var stepKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var flow in model.Flows)
            foreach (var step in flow.Steps)
                if (!string.IsNullOrWhiteSpace(step.Key)) stepKeys.Add(step.Key);
        stepKeys.UnionWith(model.NodeNames);

        foreach (var machine in model.Machines)
        {
            var label = $"[Machine] {machine.MachineId}";

            if (!seenIds.Add(machine.MachineId))
                Report(sink, UsharpCodes.MachineIdDuplicate,
                    $"{label}: 同名状态机重复声明（类型级定义须唯一）", machine);

            if (string.IsNullOrWhiteSpace(machine.MachineId) || !MachineIdPattern.IsMatch(machine.MachineId))
                Report(sink, UsharpCodes.MachineShapeInvalid,
                    $"{label}: id 须形如 agent.<aggregate>.<machine>（小写/数字/连字符）", machine);

            foreach (var key in machine.UnknownFieldKeys)
            {
                if (UsharpMachineDecl.ForbiddenFields.Contains(key, StringComparer.OrdinalIgnoreCase))
                    Report(sink, UsharpCodes.MachineInstanceFieldForbidden,
                        $"{label}: 含实例字段 '{key}'（定义只允许类型级事实；实例状态归状态内核）", machine);
                else
                    Report(sink, UsharpCodes.MachineShapeInvalid,
                        $"{label}: 未知字段 '{key}'（头字段 over/version/initial/terminal/authority/impl；"
                        + "迁移行 from/event/to/step/guard/priority/internal）", machine);
            }

            var authority = (machine.Authority ?? string.Empty).Trim();
            if (!UsharpLanguage.MachineAuthorities.Contains(authority, StringComparer.OrdinalIgnoreCase))
            {
                Report(sink, UsharpCodes.MachineShapeInvalid,
                    $"{label}: authority='{authority}' 不在闭集（{string.Join("|", UsharpLanguage.MachineAuthorities)}）", machine);
            }
            else if (machine.IsExternal)
            {
                // 外部权威机：声明面只登记可解析引用，拓扑由实现面承担（禁复制第二拓扑）。
                if (string.IsNullOrWhiteSpace(machine.Impl))
                    Report(sink, UsharpCodes.MachineShapeInvalid,
                        $"{label}: authority=external 时 impl= 必填（外部实现引用不可空）", machine);

                if (machine.Version is not null
                    || !string.IsNullOrWhiteSpace(machine.Initial)
                    || machine.Terminal.Count > 0
                    || !string.IsNullOrWhiteSpace(machine.OverSpaceId)
                    || machine.Transitions.Count > 0
                    || machine.UnparsedLineIssues.Count > 0)
                {
                    Report(sink, UsharpCodes.MachineShapeInvalid,
                        $"{label}: authority=external 禁声明拓扑（over/version/initial/terminal/transition）"
                        + "——外部机只登记引用，拓扑归实现面", machine);
                }

                continue;
            }

            if (machine.Version is null || machine.Version <= 0)
                Report(sink, UsharpCodes.MachineShapeInvalid,
                    $"{label}: version 缺失或非正整数（事件/投影都带版本）", machine);

            if (string.IsNullOrWhiteSpace(machine.Initial))
                Report(sink, UsharpCodes.MachineShapeInvalid, $"{label}: initial= 缺失", machine);

            if (machine.Terminal.Count == 0)
                Report(sink, UsharpCodes.MachineShapeInvalid, $"{label}: terminal= 为空（终态集非空）", machine);

            foreach (var issue in machine.UnparsedLineIssues)
                Report(sink, UsharpCodes.MachineShapeInvalid,
                    $"{label}: 迁移行不可解析（'{issue.Text}'）—— 形如 "
                    + "transition from=<s> | event=<e> | to=<s> [| step=…]",
                    machine, issue.LineNumber);

            if (string.IsNullOrWhiteSpace(machine.OverSpaceId)
                || !model.Spaces.TryGet(machine.OverSpaceId, out var space))
            {
                Report(sink, UsharpCodes.MachineSpaceUnknown,
                    $"{label}: over='{machine.OverSpaceId ?? "(缺 over=)"}' 未声明", machine);
                continue;
            }

            if (space.Kind != UsharpSpaceKind.Terms)
            {
                Report(sink, UsharpCodes.MachineSpaceUnknown,
                    $"{label}: over='{space.SpaceId}' 不是 kind=terms 词元空间", machine);
                continue;
            }

            ValidateTermsAndTransitions(machine, space, sink, stepKeys);
        }
    }

    /// <summary>词元/迁移/终态/步骤/可达性判据（over 空间已确认是 kind=terms）。</summary>
    private static void ValidateTermsAndTransitions(
        UsharpMachineDecl machine, UsharpSpaceDecl space,
        IConversionDiagnosticSink sink, IReadOnlySet<string> stepKeys)
    {
        var label = $"[Machine] {machine.MachineId}";
        var stateAxis = space.Axes.FirstOrDefault(a => string.Equals(a.Name, "state", StringComparison.Ordinal));
        var eventAxis = space.Axes.FirstOrDefault(a => string.Equals(a.Name, "event", StringComparison.Ordinal));

        if (stateAxis is null || stateAxis.Terms.Count == 0)
            Report(sink, UsharpCodes.MachineSpaceUnknown,
                $"{label}: 空间 '{space.SpaceId}' 缺 state 词元轴（terms=<状态集>）", machine);
        if (eventAxis is null || eventAxis.Terms.Count == 0)
            Report(sink, UsharpCodes.MachineSpaceUnknown,
                $"{label}: 空间 '{space.SpaceId}' 缺 event 词元轴（terms=<事件集>）", machine);
        if (stateAxis is null || eventAxis is null) return;

        CheckState(sink, machine, stateAxis, machine.Initial, "initial");
        foreach (var terminal in machine.Terminal)
            CheckState(sink, machine, stateAxis, terminal, "terminal");

        var byFromEvent = new Dictionary<string, UsharpMachineTransition>(StringComparer.Ordinal);
        foreach (var transition in machine.Transitions)
        {
            CheckState(sink, machine, stateAxis, transition.From, "from");
            CheckState(sink, machine, stateAxis, transition.To, "to");
            CheckEvent(sink, machine, eventAxis, transition.Event);

            var key = transition.From + "|" + transition.Event;
            if (!byFromEvent.TryAdd(key, transition))
                Report(sink, UsharpCodes.MachineTransitionDuplicate,
                    $"{label}: (from,event)=({transition.From},{transition.Event}) 重复声明"
                    + "（迁移须唯一裁决）", machine, transition.LineNumber);

            if (!string.IsNullOrWhiteSpace(transition.Step) && !stepKeys.Contains(transition.Step))
                Report(sink, UsharpCodes.MachineStepUndeclared,
                    $"{label}: step='{transition.Step}' 未在声明闭包注册"
                    + "（须为已声明 [Node] 名或 [Flow] 步骤键）", machine, transition.LineNumber);
        }

        var terminals = new HashSet<string>(machine.Terminal, StringComparer.Ordinal);
        foreach (var transition in machine.Transitions)
            if (terminals.Contains(transition.From))
                Report(sink, UsharpCodes.MachineTerminalOutgoing,
                    $"{label}: 终态 '{transition.From}' 存在出边（--{transition.Event}--> '{transition.To}'）",
                    machine, transition.LineNumber);

        ReportUnreachable(sink, machine);
    }

    private static void CheckState(
        IConversionDiagnosticSink sink, UsharpMachineDecl machine, UsharpAxis stateAxis, string state, string field)
    {
        if (string.IsNullOrWhiteSpace(state)) return;   // 缺字段已由形态判据报出
        if (stateAxis.Terms.Contains(state, StringComparer.Ordinal)) return;
        Report(sink, UsharpCodes.MachineTermUndeclared,
            $"[Machine] {machine.MachineId}: {field}='{state}' 未在状态词元声明"
            + $"（合法状态：{string.Join("/", stateAxis.Terms)}）", machine);
    }

    private static void CheckEvent(
        IConversionDiagnosticSink sink, UsharpMachineDecl machine, UsharpAxis eventAxis, string evt)
    {
        if (string.IsNullOrWhiteSpace(evt)) return;
        if (eventAxis.Terms.Contains(evt, StringComparer.Ordinal)) return;
        Report(sink, UsharpCodes.MachineTermUndeclared,
            $"[Machine] {machine.MachineId}: event='{evt}' 未在事件词元声明"
            + $"（合法事件：{string.Join("/", eventAxis.Terms)}）", machine);
    }

    /// <summary>可达性：从 initial 沿迁移表遍历；未被覆盖的状态 = 不可达（状态图不连通）。</summary>
    private static void ReportUnreachable(IConversionDiagnosticSink sink, UsharpMachineDecl machine)
    {
        if (string.IsNullOrWhiteSpace(machine.Initial)) return;

        var edges = machine.Transitions
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(t => t.To).Distinct(StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);
        var reachable = new HashSet<string>(StringComparer.Ordinal) { machine.Initial };
        var queue = new Queue<string>();
        queue.Enqueue(machine.Initial);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!edges.TryGetValue(current, out var targets)) continue;
            foreach (var target in targets)
                if (reachable.Add(target)) queue.Enqueue(target);
        }

        var declared = new HashSet<string>(StringComparer.Ordinal) { machine.Initial };
        declared.UnionWith(machine.Terminal);
        foreach (var transition in machine.Transitions)
        {
            declared.Add(transition.From);
            declared.Add(transition.To);
        }

        foreach (var state in declared.Where(s => !reachable.Contains(s)))
            Report(sink, UsharpCodes.MachineUnreachableState,
                $"[Machine] {machine.MachineId}: 状态 '{state}' 从 initial='{machine.Initial}' 不可达", machine);
    }

    private static void Report(
        IConversionDiagnosticSink sink, string code, string message, UsharpMachineDecl machine, int? line = null)
        => sink.Report(UsharpGateDiagnostics.Error(code, message, machine.SourceFile, line ?? machine.LineNumber));
}
