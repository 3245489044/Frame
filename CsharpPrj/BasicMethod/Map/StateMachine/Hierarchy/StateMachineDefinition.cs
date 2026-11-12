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

        /// <summary>首个顶层状态（无父；仅诊断/展示用——允许顶层多状态，不构成唯一根）。</summary>
        public StateId FirstTopLevelState
            => States.FirstOrDefault(s => s.Parent is null)?.Id
               ?? throw new StateMachineConfigurationException($"状态机 '{Id}' 缺少顶层状态");

        /// <summary>[dep] 旧名（误导性：顶层可多状态）；等价 <see cref="FirstTopLevelState"/>。</summary>
        [Obsolete("语义已更名：顶层可多状态，请使用 FirstTopLevelState（仅诊断用）。")]
        public StateId Root => FirstTopLevelState;

        /// <summary>复合态的初始子态（显式 InitialChild 优先，否则唯一/首个声明子态；非复合 ⇒ null）。</summary>
        public StateId? InitialChildOf(StateNode node)
        {
            if (!node.IsComposite) return null;
            if (node.InitialChild is { } initial) return initial;
            return States.FirstOrDefault(s => s.Parent is { } p && p.Name == node.Id.Name)?.Id;
        }

        /// <summary>state 是否等于 ancestor 或位于其下（单一父链遍历实现）。</summary>
        public bool IsDescendant(StateId state, StateId ancestor)
        {
            var cur = state;
            for (var guard = 0; guard < 128; guard++)
            {
                if (string.Equals(cur.Name, ancestor.Name, StringComparison.Ordinal)) return true;
                if (!TryGet(cur, out var node) || node.Parent is not { } parent) return false;
                cur = parent;
            }
            return false;
        }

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
            while (InitialChildOf(cur) is { } next)
            {
                if (++guard > 64) throw new StateMachineConfigurationException($"初始子态链过深: '{composite.Name}'");
                cur = Get(next);
            }
            return cur.Id;
        }
    }
}
