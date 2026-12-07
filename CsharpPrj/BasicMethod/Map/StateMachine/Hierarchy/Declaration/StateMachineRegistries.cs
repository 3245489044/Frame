using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy.Declaration
{
    /// <summary>步骤注册表（声明 <c>step=</c> → 可执行体；未注册 ⇒ 编译期拒绝，禁静默降级）。</summary>
    public interface IStateStepCatalog
    {
        bool TryResolve(string stepId, out Func<TransitionContext, CancellationToken, ValueTask> handler);
    }

    /// <summary>守卫注册表（声明 <c>guard=</c> → 纯谓词；未注册 ⇒ 编译期拒绝）。</summary>
    public interface IStateGuardCatalog
    {
        bool TryResolve(string guardId, out Func<TransitionContext, bool> guard);
    }

    /// <summary>进程内步骤注册表（重复 id ⇒ 抛；禁第二实现覆盖）。</summary>
    public sealed class InMemoryStateStepCatalog : IStateStepCatalog
    {
        private readonly ConcurrentDictionary<string, Func<TransitionContext, CancellationToken, ValueTask>> _handlers =
            new(StringComparer.Ordinal);

        public void Add(string stepId, Func<TransitionContext, CancellationToken, ValueTask> handler)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
            ArgumentNullException.ThrowIfNull(handler);
            if (!_handlers.TryAdd(stepId, handler))
                throw new StateMachineConfigurationException($"步骤重复注册：'{stepId}'");
        }

        public bool TryResolve(string stepId, out Func<TransitionContext, CancellationToken, ValueTask> handler)
            => _handlers.TryGetValue(stepId ?? string.Empty, out handler!);
    }

    /// <summary>进程内守卫注册表（重复 id ⇒ 抛）。</summary>
    public sealed class InMemoryStateGuardCatalog : IStateGuardCatalog
    {
        private readonly ConcurrentDictionary<string, Func<TransitionContext, bool>> _guards =
            new(StringComparer.Ordinal);

        public void Add(string guardId, Func<TransitionContext, bool> guard)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(guardId);
            ArgumentNullException.ThrowIfNull(guard);
            if (!_guards.TryAdd(guardId, guard))
                throw new StateMachineConfigurationException($"守卫重复注册：'{guardId}'");
        }

        public bool TryResolve(string guardId, out Func<TransitionContext, bool> guard)
            => _guards.TryGetValue(guardId ?? string.Empty, out guard!);
    }

    /// <summary>编译产物：声明 + 内核定义 + 迁移→步骤表（<c>from|event</c> → stepId）。</summary>
    public sealed record CompiledStateMachine(
        StateMachineDeclaration Declaration,
        StateMachineDefinition Definition,
        IReadOnlyDictionary<string, string> StepByTransition);

    /// <summary>已编译状态机目录（id → 编译产物；重复 id ⇒ 抛）。</summary>
    public sealed class StateMachineDeclarationCatalog
    {
        private readonly ConcurrentDictionary<string, CompiledStateMachine> _machines =
            new(StringComparer.Ordinal);

        public void Add(CompiledStateMachine compiled)
        {
            ArgumentNullException.ThrowIfNull(compiled);
            var id = compiled.Declaration.Id;
            if (!_machines.TryAdd(id, compiled))
                throw new StateMachineConfigurationException($"状态机重复定义：'{id}'（每种聚合恰一份）");
        }

        public bool TryGet(string id, out CompiledStateMachine compiled)
            => _machines.TryGetValue(id ?? string.Empty, out compiled!);

        /// <summary>
        /// 声明目录 → 运行期唯一入口：按类型 id 建子机实例（每实例键一个运行时）。
        /// <para>未登记的机器 ⇒ false（调用方必须显式 UnhandledEvent / fail-fast，禁回退隐式默认机）。</para>
        /// </summary>
        public bool TryCreateRuntime(string id, string? instanceKey, out StateMachineRuntime runtime)
        {
            if (_machines.TryGetValue(id ?? string.Empty, out var compiled))
            {
                runtime = new StateMachineRuntime(compiled.Definition, instanceKey);
                return true;
            }

            runtime = null!;
            return false;
        }

        public IReadOnlyList<CompiledStateMachine> All
            => _machines.Values.OrderBy(m => m.Declaration.Id, StringComparer.Ordinal).ToList();

        public int Count => _machines.Count;
    }
}
