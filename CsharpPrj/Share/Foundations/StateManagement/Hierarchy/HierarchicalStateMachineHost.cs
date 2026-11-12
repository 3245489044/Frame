using System;
using System.Threading;
using System.Threading.Tasks;
using Modules.StateMachine.Hierarchy;

namespace Share.StateManagement.Hierarchy
{
    /// <summary>
    /// HSM 宿主：唯一持久化/发布入口（存储键 = StateKey("statemachine", scope, machineId)）。
    /// 不复制业务状态；快照缺失 ⇒ 从定义初始态开始，不伪造中间态。
    /// </summary>
    public sealed class HierarchicalStateMachineHost
    {
        private readonly IStateStore? _store;
        private readonly StateSubscriptionHub? _hub;

        public HierarchicalStateMachineHost(
            string machineId,
            StateMachineDefinition definition,
            string scope,
            IStateStore? store = null,
            StateSubscriptionHub? hub = null)
        {
            if (string.IsNullOrWhiteSpace(machineId)) throw new ArgumentException("machineId 不能为空", nameof(machineId));
            if (string.IsNullOrWhiteSpace(scope)) throw new ArgumentException("scope 不能为空", nameof(scope));
            MachineId = machineId;
            Scope = scope;
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            Runtime = new StateMachineRuntime(definition, machineId);
            Key = new StateKey("statemachine", scope, machineId);
            _store = store;
            _hub = hub;
        }

        public string MachineId { get; }

        public string Scope { get; }

        public StateMachineDefinition Definition { get; }

        public StateMachineRuntime Runtime { get; }

        public StateKey Key { get; }

        public StateSnapshot Snapshot => Runtime.Snapshot;

        public async Task StartAsync(CancellationToken ct = default)
        {
            await Runtime.StartAsync(ct).ConfigureAwait(false);
            await PersistAsync().ConfigureAwait(false);
        }

        public async Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default)
        {
            var handled = await Runtime.SendAsync(evt, ct).ConfigureAwait(false);
            if (handled) await PersistAsync().ConfigureAwait(false);
            return handled;
        }

        /// <summary>从存储恢复（缺失 ⇒ 不恢复，返回 false；不伪造）。</summary>
        public bool RestoreFromStore()
        {
            if (_store is null) return false;
            var json = _store.Get(Key.FullKey);
            if (string.IsNullOrWhiteSpace(json)) return false;
            Runtime.Restore(StateMachineSnapshotCodec.Deserialize(json!));
            return true;
        }

        private Task PersistAsync()
        {
            var snapshot = Snapshot;
            _store?.Set(Key.FullKey, StateMachineSnapshotCodec.Serialize(snapshot));
            _hub?.Publish(Key, snapshot, snapshot.Sequence, MachineId);
            return Task.CompletedTask;
        }
    }
}
