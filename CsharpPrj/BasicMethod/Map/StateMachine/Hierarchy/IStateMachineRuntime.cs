using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>层级状态机运行时（外部只能 SendAsync）。</summary>
    public interface IStateMachineRuntime
    {
        StateSnapshot Snapshot { get; }

        Task StartAsync(CancellationToken ct = default);

        Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default);
    }

    /// <summary>正交区域（静态单机或动态按 key 建子机）。</summary>
    public interface IStateMachineRegion
    {
        string Id { get; }

        bool IsDynamic { get; }

        StateSnapshot Snapshot { get; }

        Task StartAsync(CancellationToken ct = default);

        Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default);

        IStateMachineRuntime GetOrCreateChild(string key);

        bool RemoveChild(string key);
    }

    /// <summary>正交区域实现：动态区域按 key 维护子机；静态区域 = 单子机。</summary>
    public sealed class OrthogonalRegionRuntime : IStateMachineRegion
    {
        private readonly RegionDefinition _definition;
        private readonly ConcurrentDictionary<string, StateMachineRuntime> _children = new(StringComparer.Ordinal);

        public OrthogonalRegionRuntime(RegionDefinition definition)
            => _definition = definition ?? throw new ArgumentNullException(nameof(definition));

        public string Id => _definition.Id;

        public bool IsDynamic => _definition.Dynamic;

        public IReadOnlyDictionary<string, StateMachineRuntime> Children => _children;

        public StateSnapshot Snapshot
        {
            get
            {
                if (IsDynamic)
                {
                    var regionId = new StateId(_definition.Definition.Id, Id);
                    var map = new Dictionary<string, StateSnapshot>(StringComparer.Ordinal);
                    foreach (var pair in _children) map[pair.Key] = pair.Value.Snapshot;
                    return new StateSnapshot(regionId, new[] { regionId }, map,
                        new Dictionary<string, StateId>(), 0, null);
                }

                return _children.TryGetValue(Id, out var only)
                    ? only.Snapshot
                    : StateSnapshot.Empty(new StateId(_definition.Definition.Id, Id));
            }
        }

        public async Task StartAsync(CancellationToken ct = default)
        {
            if (!IsDynamic)
            {
                var child = GetOrCreateChild(Id);
                await child.StartAsync(ct).ConfigureAwait(false);
            }
        }

        public Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default)
        {
            if (IsDynamic)
            {
                if (evt.Payload is string key && _children.TryGetValue(key, out var child))
                    return child.SendAsync(evt, ct);
                return Task.FromResult(false);
            }

            return _children.TryGetValue(Id, out var only)
                ? only.SendAsync(evt, ct)
                : Task.FromResult(false);
        }

        public IStateMachineRuntime GetOrCreateChild(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            var runtime = _children.GetOrAdd(key, _ => new StateMachineRuntime(_definition.Definition, key));
            if (_definition.CompletionSignalsParent)
                runtime.OnTerminal = async (snapshot, ct) =>
                {
                    if (RuntimeCompleted is not null)
                        await RuntimeCompleted(Id, snapshot, ct).ConfigureAwait(false);
                };
            return runtime;
        }

        public bool RemoveChild(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            return _children.TryRemove(key, out _);
        }

        /// <summary>子机终态回调（父机用于接住 completed 事件）。</summary>
        public Func<string, StateSnapshot, CancellationToken, Task>? RuntimeCompleted { get; set; }
    }
}
