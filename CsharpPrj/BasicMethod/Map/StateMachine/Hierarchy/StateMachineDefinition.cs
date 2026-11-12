using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>
    /// 层级状态机定义（不可变）。所有查询按状态名（Name）索引。
    /// </summary>
    public sealed class StateMachineDefinition
    {
        private readonly Dictionary<string, StateNode> _states;
        private readonly Dictionary<string, int> _order;

        public StateMachineDefinition(
            string id,
            StateId initial,
            IReadOnlyList<StateNode> states,
            IReadOnlyList<TransitionDefinition> transitions)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new StateMachineConfigurationException("状态机 Id 不能为空");
            Id = id;
            Initial = initial;
            States = states ?? throw new ArgumentNullException(nameof(states));
            Transitions = transitions ?? throw new ArgumentNullException(nameof(transitions));

            _states = new Dictionary<string, StateNode>(StringComparer.Ordinal);
            _order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < States.Count; i++)
            {
                var s = States[i] with { DeclarationIndex = i };
                if (!_states.TryAdd(s.Id.Name, s))
                    throw new StateMachineConfigurationException($"状态重复定义: '{s.Id.Name}'");
                _order[s.Id.Name] = i;
            }
        }

        public string Id { get; }

        public StateId Initial { get; }

        public IReadOnlyList<StateNode> States { get; }

        public IReadOnlyList<TransitionDefinition> Transitions { get; }

        public StateNode Get(StateId id)
            => _states.TryGetValue(id.Name, out var node)
                ? node
                : throw new StateMachineConfigurationException($"状态未定义: '{id.Name}' (machine={Id})");

        public bool TryGet(StateId id, out StateNode node)
            => _states.TryGetValue(id.Name, out node!);

        public int IndexOf(StateId id)
            => _order.TryGetValue(id.Name, out var i) ? i : int.MaxValue;

        /// <summary>根状态（无父）。</summary>
        public StateId Root
            => States.FirstOrDefault(s => s.Parent is null)?.Id
               ?? throw new StateMachineConfigurationException($"状态机 '{Id}' 缺少根状态");

        /// <summary>root → target 的路径（按 Parent 链）。</summary>
        public IReadOnlyList<StateId> PathTo(StateId target)
        {
            var chain = new List<StateId>();
            var cur = Get(target);
            while (true)
            {
                chain.Add(cur.Id);
                if (cur.Parent is not { } parent) break;
                cur = Get(parent);
            }
            chain.Reverse();
            return chain;
        }

        /// <summary>复合态的初始叶子（沿 InitialChild / 唯一子状态下钻）。</summary>
        public StateId ResolveInitialLeaf(StateId composite)
        {
            var cur = Get(composite);
            var guard = 0;
            while (cur.IsComposite)
            {
                if (++guard > 64) throw new StateMachineConfigurationException($"初始子态链过深: '{composite.Name}'");
                var next = cur.InitialChild;
                if (next is null)
                {
                    var child = States.FirstOrDefault(s => s.Parent is { } p && p.Name == cur.Id.Name);
                    if (child is null) break;
                    next = child.Id;
                }
                cur = Get(next.Value);
            }
            return cur.Id;
        }
    }
}
