using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy
{
    public static partial class StateMachineDefinitionValidator
    {
        private static void ValidateReachability(StateMachineDefinition definition, List<string> errors)
        {
            var reachable = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<StateId>();
            queue.Enqueue(definition.Initial);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                if (!reachable.Add(id.Name)) continue;
                if (!definition.TryGet(id, out var node)) continue;
                if (node.InitialChild is { } child) queue.Enqueue(child);
                if (node.Regions is { Count: > 0 })
                    foreach (var region in node.Regions)
                        if (!region.Definition.Initial.IsEmpty) queue.Enqueue(region.Definition.Initial);
                foreach (var t in definition.Transitions.Where(t => IsUnder(definition, id, t.From)))
                    queue.Enqueue(t.To);
            }

            foreach (var state in definition.States.Where(s => !s.IsComposite && !s.IsTerminal))
                if (!reachable.Contains(state.Id.Name))
                    errors.Add($"非终态不可达: '{state.Id.Name}'");
        }

        private static bool IsUnder(StateMachineDefinition definition, StateId state, StateId ancestor)
        {
            var cur = state;
            var guard = 0;
            while (++guard < 128)
            {
                if (string.Equals(cur.Name, ancestor.Name, StringComparison.Ordinal)) return true;
                if (!definition.TryGet(cur, out var node) || node.Parent is not { } parent) return false;
                cur = parent;
            }
            return false;
        }
    }
}
