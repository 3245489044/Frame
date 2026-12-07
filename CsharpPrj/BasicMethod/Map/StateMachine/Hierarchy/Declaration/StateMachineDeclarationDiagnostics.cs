using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy.Declaration
{
    /// <summary>结构化诊断（唯一判据载体：PS 门禁 / 单测 / 装配期共用同一份 Code/Message/Path）。</summary>
    public sealed record StateMachineDeclarationDiagnostic(string Code, string Message, string Path);

    /// <summary>
    /// 状态机声明诊断（**唯一实现**）：schema / 状态闭包 / 迁移唯一 / 终态封闭 / 可达 / 层级路径禁用。
    /// <para>禁在 PS 门禁或单测里重写同一组判据：重复实现 = ANTI-DUPLICATED-IMPLEMENTATION。</para>
    /// </summary>
    public static class StateMachineDeclarationDiagnostics
    {
        public static IReadOnlyList<StateMachineDeclarationDiagnostic> Diagnose(StateMachineDeclaration declaration)
        {
            var diagnostics = new List<StateMachineDeclarationDiagnostic>();
            if (declaration is null)
            {
                diagnostics.Add(new StateMachineDeclarationDiagnostic("SM-DECL-NULL", "声明为 null", "(null)"));
                return diagnostics;
            }

            var machinePath = string.IsNullOrWhiteSpace(declaration.Id) ? "(unknown)" : declaration.Id;

            if (string.IsNullOrWhiteSpace(declaration.Id))
                Add("SM-ID-EMPTY", "Id 为空", machinePath);
            if (declaration.Version <= 0)
                Add("SM-VERSION", $"version 必须为正整数（实际 {declaration.Version}）", machinePath);

            var states = declaration.States ?? Array.Empty<string>();
            if (states.Count == 0)
                Add("SM-STATES-EMPTY", "States 为空（状态集须非空）", machinePath);
            else if (states.Distinct(StringComparer.Ordinal).Count() != states.Count)
                Add("SM-STATES-DUPLICATE", "States 含重复项（状态名须唯一）", machinePath);

            for (var index = 0; index < states.Count; index++)
            {
                var state = states[index];
                var path = machinePath + "/states[" + index + "]";
                if (string.IsNullOrWhiteSpace(state))
                    Add("SM-STATE-EMPTY", "States 含空状态名", path);
                else if (state.Contains('/'))
                    Add("SM-STATE-PATH", $"状态 '{state}' 含 '/'：层级机路径 v1 不支持（层级语法随 P4 扩展）", path);
            }

            if (string.IsNullOrWhiteSpace(declaration.Initial) || !states.Contains(declaration.Initial, StringComparer.Ordinal))
                Add("SM-INITIAL", $"Initial='{declaration.Initial}' 不在 States 内", machinePath + "/initial");

            var terminal = declaration.Terminal ?? Array.Empty<string>();
            if (terminal.Count == 0)
                Add("SM-TERMINAL-EMPTY", "Terminal 为空（终态集须非空）", machinePath + "/terminal");
            foreach (var state in terminal)
            {
                if (!states.Contains(state, StringComparer.Ordinal))
                    Add("SM-TERMINAL-UNKNOWN", $"终态 '{state}' 不在 States 内", machinePath + "/terminal");
            }

            var transitions = declaration.Transitions ?? Array.Empty<StateMachineTransitionDeclaration>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < transitions.Count; index++)
            {
                var transition = transitions[index];
                var path = machinePath + "/transitions[" + index + "]";
                if (transition is null) { Add("SM-TRANSITION-NULL", "Transitions 含 null 项", path); continue; }

                if (!states.Contains(transition.From, StringComparer.Ordinal))
                    Add("SM-TRANSITION-FROM", $"迁移 From='{transition.From}' 不在 States 内", path);
                if (!states.Contains(transition.To, StringComparer.Ordinal))
                    Add("SM-TRANSITION-TO", $"迁移 To='{transition.To}' 不在 States 内", path);
                if (string.IsNullOrWhiteSpace(transition.Event))
                    Add("SM-TRANSITION-EVENT", $"迁移 {transition.From}→{transition.To} 缺少 Event", path);
                if (!keys.Add(StateMachineDeclaration.KeyOf(transition.From, transition.Event)))
                    Add("SM-TRANSITION-DUPLICATE",
                        $"迁移 (from,event)=({transition.From},{transition.Event}) 重复声明", path);
                if (terminal.Contains(transition.From, StringComparer.Ordinal))
                    Add("SM-TERMINAL-OUT",
                        $"终态 '{transition.From}' 存在出边（--{transition.Event}--> '{transition.To}'）", path);
            }

            foreach (var unreachable in Unreachable(declaration, states))
                Add("SM-UNREACHABLE", $"状态 '{unreachable}' 从 initial='{declaration.Initial}' 不可达", machinePath + "/states");

            return diagnostics;

            void Add(string code, string message, string path)
                => diagnostics.Add(new StateMachineDeclarationDiagnostic(code, message, path));
        }

        private static IReadOnlyList<string> Unreachable(
            StateMachineDeclaration declaration, IReadOnlyList<string> states)
        {
            if (string.IsNullOrWhiteSpace(declaration.Initial)) return Array.Empty<string>();

            var edges = (declaration.Transitions ?? Array.Empty<StateMachineTransitionDeclaration>())
                .Where(t => t is not null)
                .GroupBy(t => t.From, StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(t => t.To).Distinct(StringComparer.Ordinal).ToArray(),
                    StringComparer.Ordinal);

            var reachable = new HashSet<string>(StringComparer.Ordinal) { declaration.Initial };
            var queue = new Queue<string>();
            queue.Enqueue(declaration.Initial);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!edges.TryGetValue(current, out var targets)) continue;
                foreach (var target in targets)
                    if (reachable.Add(target)) queue.Enqueue(target);
            }

            return states.Where(s => !reachable.Contains(s)).ToList();
        }
    }
}
