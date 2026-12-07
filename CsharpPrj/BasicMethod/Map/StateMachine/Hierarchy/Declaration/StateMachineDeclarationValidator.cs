using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy.Declaration
{
    /// <summary>
    /// 声明面校验器（数据层）：schema / 状态闭包 / 迁移唯一 / 终态封闭 / 可达 / 层级路径禁用。
    /// <para>
    /// 与 <see cref="StateMachineDefinitionValidator"/> 分工：本类判**声明数据**（含实例字段与层级路径禁则），
    /// 结构完整性在编译后由内核校验器复算（不重写第二套内核校验）。
    /// </para>
    /// </summary>
    public static class StateMachineDeclarationValidator
    {
        public static IReadOnlyList<string> Validate(StateMachineDeclaration declaration)
        {
            var errors = new List<string>();
            if (declaration is null) return new[] { "声明为 null" };

            if (string.IsNullOrWhiteSpace(declaration.Id))
                errors.Add("Id 为空");
            if (declaration.Version <= 0)
                errors.Add($"version 必须为正整数（实际 {declaration.Version}）");

            var states = declaration.States ?? Array.Empty<string>();
            if (states.Count == 0)
                errors.Add("States 为空（状态集须非空）");
            else if (states.Distinct(StringComparer.Ordinal).Count() != states.Count)
                errors.Add("States 含重复项（状态名须唯一）");

            foreach (var state in states)
            {
                if (string.IsNullOrWhiteSpace(state))
                    errors.Add("States 含空状态名");
                else if (state.Contains('/'))
                    errors.Add($"状态 '{state}' 含 '/'：层级机路径 v1 不支持（层级语法随 P4 扩展）");
            }

            if (string.IsNullOrWhiteSpace(declaration.Initial) || !states.Contains(declaration.Initial, StringComparer.Ordinal))
                errors.Add($"Initial='{declaration.Initial}' 不在 States 内");

            var terminal = declaration.Terminal ?? Array.Empty<string>();
            if (terminal.Count == 0)
                errors.Add("Terminal 为空（终态集须非空）");
            foreach (var state in terminal)
                if (!states.Contains(state, StringComparer.Ordinal))
                    errors.Add($"终态 '{state}' 不在 States 内");

            var transitions = declaration.Transitions ?? Array.Empty<StateMachineTransitionDeclaration>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var transition in transitions)
            {
                if (transition is null) { errors.Add("Transitions 含 null 项"); continue; }
                if (!states.Contains(transition.From, StringComparer.Ordinal))
                    errors.Add($"迁移 From='{transition.From}' 不在 States 内");
                if (!states.Contains(transition.To, StringComparer.Ordinal))
                    errors.Add($"迁移 To='{transition.To}' 不在 States 内");
                if (string.IsNullOrWhiteSpace(transition.Event))
                    errors.Add($"迁移 {transition.From}→{transition.To} 缺少 Event");
                if (!keys.Add(StateMachineDeclaration.KeyOf(transition.From, transition.Event)))
                    errors.Add($"迁移 (from,event)=({transition.From},{transition.Event}) 重复声明");
                if (terminal.Contains(transition.From, StringComparer.Ordinal))
                    errors.Add($"终态 '{transition.From}' 存在出边（--{transition.Event}--> '{transition.To}'）");
            }

            foreach (var unreachable in Unreachable(declaration, states))
                errors.Add($"状态 '{unreachable}' 从 initial='{declaration.Initial}' 不可达");

            return errors;
        }

        public static void ValidateAndThrow(StateMachineDeclaration declaration)
        {
            var errors = Validate(declaration);
            if (errors.Count == 0) return;
            throw new StateMachineConfigurationException(
                $"状态机声明校验失败 '{declaration?.Id}': " + string.Join(" | ", errors));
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
