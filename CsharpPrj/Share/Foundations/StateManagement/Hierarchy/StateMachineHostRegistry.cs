using System;
using System.Collections.Concurrent;
using Modules.StateMachine.Hierarchy;

namespace Share.StateManagement.Hierarchy
{
    /// <summary>每 (scope, machineId) 一个 HSM 宿主；键 = scope + machineId。</summary>
    public sealed class StateMachineHostRegistry
    {
        private readonly ConcurrentDictionary<string, HierarchicalStateMachineHost> _hosts =
            new(StringComparer.Ordinal);

        public HierarchicalStateMachineHost GetOrCreate(
            string scope,
            string machineId,
            StateMachineDefinition definition,
            IStateStore? store = null,
            StateSubscriptionHub? hub = null)
        {
            var key = scope + "|" + machineId;
            return _hosts.GetOrAdd(key, _ =>
            {
                var host = new HierarchicalStateMachineHost(machineId, definition, scope, store, hub);
                host.RestoreFromStore();
                return host;
            });
        }

        public HierarchicalStateMachineHost? TryGet(string scope, string machineId)
            => _hosts.TryGetValue(scope + "|" + machineId, out var host) ? host : null;

        public bool Remove(string scope, string machineId)
            => _hosts.TryRemove(scope + "|" + machineId, out _);
    }
}
