using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy.Adapters
{
    /// <summary>
    /// 平面状态机 → 区域适配器：把 <see cref="IStateMachine{TState}"/> 包装为 HSM 区域（兼容层，不复制状态）。
    /// </summary>
    public sealed class FlatMachineRegionAdapter<TState> : IStateMachineRegion
        where TState : struct, Enum
    {
        private readonly IStateMachine<TState> _machine;

        public FlatMachineRegionAdapter(string id, IStateMachine<TState> machine)
        {
            Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("区域 Id 不能为空", nameof(id)) : id;
            _machine = machine ?? throw new ArgumentNullException(nameof(machine));
        }

        public string Id { get; }

        public bool IsDynamic => false;

        public StateSnapshot Snapshot
        {
            get
            {
                var state = new StateId("flat", _machine.CurrentState.ToString() ?? string.Empty);
                return new StateSnapshot(state, new[] { state },
                    new Dictionary<string, StateSnapshot>(), new Dictionary<string, StateId>(), 0, null);
            }
        }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default)
        {
            if (evt.Payload is TState target && _machine is IConditionalStateMachine<TState> conditional)
                return Task.FromResult(conditional.TryTransitionTo(target));
            return Task.FromResult(false);
        }

        public IStateMachineRuntime GetOrCreateChild(string key)
            => throw new NotSupportedException("平面适配器不支持动态子机");

        public bool RemoveChild(string key) => false;
    }

    /// <summary>
    /// 委托区域适配器：状态读取与事件施加由外部唯一写者提供（如任务池/调度器）。
    /// HSM 只做区域视图与事件路由，不复制状态。
    /// </summary>
    public sealed class DelegatedRegionAdapter : IStateMachineRegion
    {
        private readonly Func<StateSnapshot> _read;
        private readonly Func<StateEvent, CancellationToken, Task<bool>> _send;

        public DelegatedRegionAdapter(
            string id,
            Func<StateSnapshot> read,
            Func<StateEvent, CancellationToken, Task<bool>> send)
        {
            Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("区域 Id 不能为空", nameof(id)) : id;
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _send = send ?? throw new ArgumentNullException(nameof(send));
        }

        public string Id { get; }

        public bool IsDynamic => false;

        public StateSnapshot Snapshot => _read();

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default) => _send(evt, ct);

        public IStateMachineRuntime GetOrCreateChild(string key)
            => throw new NotSupportedException("委托适配器不支持动态子机");

        public bool RemoveChild(string key) => false;
    }

    /// <summary>
    /// 字符串边表区域适配器（Signal 等输入队列词表 → HSM 事件），合法边唯一权威 = 构造时声明的边集。
    /// </summary>
    public sealed class EdgeTableRegionAdapter : IStateMachineRegion
    {
        private readonly HashSet<string> _edges;
        private readonly string _initial;
        private string _current;

        public EdgeTableRegionAdapter(string id, string initial, IEnumerable<string> edges)
        {
            Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("区域 Id 不能为空", nameof(id)) : id;
            _initial = initial ?? throw new ArgumentNullException(nameof(initial));
            _current = _initial;
            _edges = new HashSet<string>(edges ?? Array.Empty<string>(), StringComparer.Ordinal);
        }

        public string Id { get; }

        public bool IsDynamic => false;

        public StateSnapshot Snapshot
        {
            get
            {
                var state = new StateId("edges", _current);
                return new StateSnapshot(state, new[] { state },
                    new Dictionary<string, StateSnapshot>(), new Dictionary<string, StateId>(), 0, null);
            }
        }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> SendAsync(StateEvent evt, CancellationToken ct = default)
        {
            var to = evt.Payload as string ?? evt.Trigger;
            if (string.Equals(_current, to, StringComparison.Ordinal)) return Task.FromResult(true);
            if (!_edges.Contains($"{_current}>{to}")) return Task.FromResult(false);
            _current = to;
            return Task.FromResult(true);
        }

        public IStateMachineRuntime GetOrCreateChild(string key)
            => throw new NotSupportedException("边表适配器不支持动态子机");

        public bool RemoveChild(string key) => false;
    }
}
