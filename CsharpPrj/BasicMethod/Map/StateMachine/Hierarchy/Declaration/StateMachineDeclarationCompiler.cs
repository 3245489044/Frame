using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy.Declaration
{
    /// <summary>
    /// 声明 → 内核定义编译器（装配期一次）：<see cref="StateMachineDeclaration"/> →
    /// <see cref="StateMachineDefinition"/>（复用既有 Builder/Validator，禁第二套内核）。
    /// <para>
    /// 步骤/守卫按注册表解析为委托；声明了但未注册 ⇒ 抛（拒绝「静默忽略动作」）。
    /// </para>
    /// </summary>
    public static class StateMachineDeclarationCompiler
    {
        public static CompiledStateMachine Compile(
            StateMachineDeclaration declaration,
            IStateStepCatalog? steps = null,
            IStateGuardCatalog? guards = null)
        {
            ArgumentNullException.ThrowIfNull(declaration);
            StateMachineDeclarationValidator.ValidateAndThrow(declaration);

            var builder = new StateMachineDefinitionBuilder(declaration.Id).Initial(declaration.Initial);
            foreach (var state in declaration.States)
                builder.State(state);

            var stepByTransition = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var transition in declaration.Transitions)
            {
                Func<TransitionContext, bool>? guard = null;
                if (!string.IsNullOrWhiteSpace(transition.Guard))
                {
                    if (guards is null || !guards.TryResolve(transition.Guard!, out guard))
                        throw new StateMachineConfigurationException(
                            $"状态机 '{declaration.Id}': 守卫 '{transition.Guard}' 未注册（拒绝静默忽略守卫）");
                }

                Func<TransitionContext, CancellationToken, ValueTask>? action = null;
                if (!string.IsNullOrWhiteSpace(transition.Step))
                {
                    if (steps is null || !steps.TryResolve(transition.Step!, out action))
                        throw new StateMachineConfigurationException(
                            $"状态机 '{declaration.Id}': 步骤 '{transition.Step}' 未注册（拒绝静默忽略步骤）");
                    stepByTransition[StateMachineDeclaration.KeyOf(transition.From, transition.Event)] = transition.Step!;
                }

                builder.Transition(
                    transition.From,
                    transition.Event,
                    transition.To,
                    guard,
                    action,
                    transition.Priority,
                    transition.Internal);
            }

            var definition = builder.Build();
            return new CompiledStateMachine(declaration, definition, stepByTransition);
        }
    }
}
