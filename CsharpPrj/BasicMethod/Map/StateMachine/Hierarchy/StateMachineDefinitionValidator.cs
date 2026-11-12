using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>定义校验（启动期 fail-fast）。</summary>
    public static partial class StateMachineDefinitionValidator
    {
        public static IReadOnlyList<string> Validate(StateMachineDefinition definition)
        {
            var errors = new List<string>();
            if (definition.States.Count == 0)
            {
                errors.Add("状态集为空");
                return errors;
            }

            var roots = definition.States.Where(s => s.Parent is null).ToArray();
            if (roots.Length == 0) errors.Add("缺少顶层状态");
            if (!definition.TryGet(definition.Initial, out var initialNode))
                errors.Add($"初始状态未定义: '{definition.Initial.Name}'");
            else if (initialNode.Parent is not null)
                errors.Add($"初始状态必须是顶层状态: '{initialNode.Id.Name}'");

            foreach (var state in definition.States)
            {
                if (state.Parent is { } parent)
                {
                    if (!definition.TryGet(parent, out _))
                        errors.Add($"父状态未定义: '{state.Id.Name}' -> '{parent.Name}'");
                }

                if (state.IsComposite)
                {
                    if (state.InitialChild is null && (state.Regions is null || state.Regions.Count == 0))
                        errors.Add($"复合态缺少初始子态或区域: '{state.Id.Name}'");
                    if (state.InitialChild is { } child)
                    {
                        if (!definition.TryGet(child, out var childNode))
                            errors.Add($"初始子态未定义: '{state.Id.Name}' -> '{child.Name}'");
                        else if (childNode.Parent is null || childNode.Parent.Value.Name != state.Id.Name)
                            errors.Add($"初始子态父引用不匹配: '{state.Id.Name}' -> '{child.Name}'");
                    }
                }
                else if (state.InitialChild is not null)
                {
                    errors.Add($"非复合态不得声明初始子态: '{state.Id.Name}'");
                }

                if (state.History != HistoryMode.None && !state.IsComposite)
                    errors.Add($"历史模式只允许在复合态声明: '{state.Id.Name}'");

                if (state.Regions is { Count: > 0 })
                {
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var region in state.Regions)
                    {
                        if (!ids.Add(region.Id))
                            errors.Add($"区域 Id 重复: '{state.Id.Name}'/{region.Id}");
                        if (region.Definition.States.Count == 0)
                            errors.Add($"区域定义缺状态: '{state.Id.Name}'/{region.Id}");
                    }
                }
            }

            foreach (var state in definition.States)
                if (!HasAncestor(definition, state))
                    errors.Add($"父链存在环或过深: '{state.Id.Name}'");

            foreach (var t in definition.Transitions)
            {
                if (string.IsNullOrWhiteSpace(t.Trigger))
                    errors.Add($"转移缺少触发器: '{t.From.Name}' -> '{t.To.Name}'");
                if (!definition.TryGet(t.From, out _))
                    errors.Add($"转移 From 未定义: '{t.From.Name}'");
                if (!definition.TryGet(t.To, out _)
                    && !(t.TargetRegion is not null && RegionContains(definition, t.TargetRegion, t.To)))
                    errors.Add($"转移 To 未定义: '{t.To.Name}' (targetRegion={t.TargetRegion ?? "-"})");
                if (definition.TryGet(t.From, out var fromNode) && fromNode.IsTerminal)
                    errors.Add($"终态不得有出边: '{t.From.Name}' --{t.Trigger}--> '{t.To.Name}'");
            }

            foreach (var g in definition.Transitions
                         .GroupBy(t => (From: t.From.Name, t.Trigger, Region: t.TargetRegion ?? string.Empty, t.Priority))
                         .Where(g => g.Count() > 1))
                errors.Add($"歧义转移（同 From/Trigger/Region/Priority）: '{g.Key.From}' --{g.Key.Trigger}--> ×{g.Count()}");

            ValidateReachability(definition, errors);
            return errors;
        }

        public static void ValidateAndThrow(StateMachineDefinition definition)
        {
            var errors = Validate(definition);
            if (errors.Count == 0) return;
            throw new StateMachineConfigurationException(
                $"状态机定义校验失败 '{definition.Id}': " + string.Join(" | ", errors));
        }

        private static bool HasAncestor(StateMachineDefinition definition, StateNode state)
        {
            var depth = 0;
            var cur = state;
            while (cur.Parent is { } parent)
            {
                if (++depth > 64) return false;
                if (!definition.TryGet(parent, out cur)) return false;
            }
            return true;
        }

        private static bool RegionContains(StateMachineDefinition definition, string regionId, StateId target)
        {
            foreach (var state in definition.States)
            {
                if (state.Regions is not { Count: > 0 }) continue;
                foreach (var region in state.Regions.Where(r => r.Id == regionId))
                    if (region.Definition.TryGet(target, out _)) return true;
            }
            return false;
        }
    }
}
