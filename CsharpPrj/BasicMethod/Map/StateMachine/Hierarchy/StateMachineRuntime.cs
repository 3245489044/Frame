using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>
    /// 层级状态机运行时：串行事件队列 + 叶→根候选 + LCA 进出 + 正交区域 + 历史 + 完成转移。
    /// 外部只能 SendAsync；动作内再 Send 会因串行门排队（不重入）。
    /// </summary>
    public sealed partial class StateMachineRuntime : IStateMachineRuntime
    {
        private readonly StateMachineDefinition _definition;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _sync = new();
        private readonly List<StateId> _path = new();
        private readonly Dictionary<string, IStateMachineRegion> _regions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, StateId> _history = new(StringComparer.Ordinal);
        private readonly Queue<(string RegionId, StateSnapshot Snapshot)> _pendingCompletions = new();

        private long _sequence;
        private StateEvent? _lastEvent;
        private string? _lastError;
        private bool _started;
        private bool _terminalRaised;

        public StateMachineRuntime(StateMachineDefinition definition, string? instanceKey = null)
        {
            _definition = definition ?? throw new ArgumentNullException(nameof(definition));
            InstanceKey = string.IsNullOrWhiteSpace(instanceKey) ? definition.Id : instanceKey!;
        }

        public string InstanceKey { get; }

        public StateMachineDefinition Definition => _definition;

        /// <summary>子机进入终态时回调（父机接住 completed）。</summary>
        public Func<StateSnapshot, CancellationToken, ValueTask>? OnTerminal { get; set; }

        public StateSnapshot Snapshot
        {
            get
            {
                lock (_sync)
                {
                    var path = _path.ToArray();
                    var regions = new Dictionary<string, StateSnapshot>(StringComparer.Ordinal);
                    foreach (var pair in _regions) regions[pair.Key] = pair.Value.Snapshot;
                    var history = new Dictionary<string, StateId>(_history, StringComparer.Ordinal);
                    var leaf = path.Length == 0 ? _definition.Initial : path[^1];
                    var terminal = _definition.TryGet(leaf, out var node) && node.IsTerminal;
                    return new StateSnapshot(_definition.Initial, path, regions, history,
                        _sequence, _lastEvent, terminal, _lastError);
                }
            }
        }

        public Task StartAsync(CancellationToken ct = default) => StartCoreAsync(ct);

        private async Task StartCoreAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_started) return;
                var path = BuildTargetPath(_definition.Initial);
                lock (_sync)
                {
                    _path.Clear();
                    _path.AddRange(path);
                }

                var ctx = new TransitionContext(_definition.Initial, path[^1],
                    new StateEvent("started"), Snapshot);
                foreach (var id in path)
                    await EntryAsync(id, ctx, ct).ConfigureAwait(false);

                lock (_sync)
                {
                    _started = true;
                    _sequence = Math.Max(1, _sequence);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
