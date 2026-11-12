using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>C# 定义构建器（Build() 内启动期校验 fail-fast）。</summary>
    public sealed class StateMachineDefinitionBuilder
    {
        private readonly string _id;
        private readonly List<StateNode> _states = new();
        private readonly List<TransitionDefinition> _transitions = new();
        private StateId? _initial;

        public StateMachineDefinitionBuilder(string id) => _id = id;

        public StateMachineDefinitionBuilder Initial(string name)
        {
            _initial = new StateId(_id, name);
            return this;
        }

        public StateMachineDefinitionBuilder State(
            string name,
            string? parent = null,
            bool composite = false,
            string? initialChild = null,
            HistoryMode history = HistoryMode.None,
            bool terminal = false,
            IReadOnlyList<RegionDefinition>? regions = null,
            Func<TransitionContext, CancellationToken, ValueTask>? onEntry = null,
            Func<TransitionContext, CancellationToken, ValueTask>? onExit = null)
        {
            _states.Add(new StateNode(
                new StateId(_id, name),
                parent is null ? null : new StateId(_id, parent),
                composite,
                initialChild is null ? null : new StateId(_id, initialChild),
                history,
                terminal,
                regions,
                onEntry,
                onExit));
            return this;
        }

        public StateMachineDefinitionBuilder Transition(
            string from,
            string trigger,
            string to,
            Func<TransitionContext, bool>? guard = null,
            Func<TransitionContext, CancellationToken, ValueTask>? action = null,
            int priority = 0,
            bool @internal = false,
            string? targetRegion = null)
        {
            _transitions.Add(new TransitionDefinition(
                new StateId(_id, from), trigger, new StateId(_id, to),
                guard, action, priority, @internal, targetRegion));
            return this;
        }

        public StateMachineDefinition Build()
        {
            var initial = _initial ?? throw new StateMachineConfigurationException($"状态机 '{_id}' 未声明初始状态");
            var definition = new StateMachineDefinition(_id, initial, _states.ToArray(), _transitions.ToArray());
            StateMachineDefinitionValidator.ValidateAndThrow(definition);
            return definition;
        }
    }
}
