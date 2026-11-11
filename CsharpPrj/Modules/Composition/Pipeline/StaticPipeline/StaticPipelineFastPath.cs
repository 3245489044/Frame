#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Modules.Pipeline.StaticPipeline
{
    /// <summary>
    /// <see cref="StaticPipeline{TContext}"/> 的稳态直通执行器：步骤存数组、<c>for</c> 循环直调，
    /// 不构造 <c>Task</c> / <c>BlockPolicy</c> / <c>BlockDiagnostic</c> / <c>BlockContext</c>。
    ///
    /// <para><b>启用条件（三条同时成立，构造期一次性确认，之后不可变）：</b></para>
    /// <list type="number">
    ///   <item><b>静态</b>：步骤集合在构造期固定。本类型只接受 <see cref="Step{TContext}"/>
    ///   （不可变 record struct 的只读副本），运行期没有增删步骤的入口，步序不会漂移。</item>
    ///   <item><b>无真异步</b>：<see cref="Step{TContext}.Execute"/> 是同步 <see cref="Action{TContext}"/>。
    ///   需要 <c>await</c> 的步骤只能走 <see cref="StaticAsyncPipeline{TContext}"/>，不进入本路径，
    ///   因此这里不存在 sync-over-async 的同步等待。</item>
    ///   <item><b>无策略</b>：<see cref="Step{TContext}"/> 不携带重试 / 超时 / 兜底 / 收敛
    ///   （只有 <see cref="Step{TContext}.IsFatal"/> 与 <see cref="Step{TContext}.CanExecute"/> 两个就地门控），
    ///   不需要 <c>BlockPolicy</c>，也没有 <c>BlockRunner</c> 的重试循环。</item>
    /// </list>
    ///
    /// <para><b>为什么绕开 <c>BlockRunner</c>：</b>那条路径每步分配 <c>Stopwatch</c>、<c>BlockPolicy</c>、
    /// 3–4 个 <c>Task&lt;T&gt;</c>、<c>BlockDiagnostic</c> 与 <c>BlockResult</c> 克隆，每次 Execute 还要
    /// <c>new BlockContext()</c>（含两个 <c>ConcurrentDictionary</c>）。静态管线不需要这些能力。</para>
    ///
    /// <para><b>语义与 <c>BlockRunner</c> 对齐：</b>
    /// <c>CanExecute</c> 为 false ⇒ 该步记为跳过（不算失败、不调钩子）；
    /// 步骤抛异常 ⇒ 记为该步失败，<see cref="Step{TContext}.IsFatal"/> 为 true 时中止后续步骤
    /// （等价于 <c>BlockRunner</c> 的 <c>fatalFailure</c> 分支）；
    /// 钩子顺序 before → execute → after。钩子自身异常在回退路径里被写进随后即被丢弃的
    /// <c>BlockContext</c>，对外不可见，这里同样吞掉。</para>
    ///
    /// <para><b>状态复用：</b>直通路径没有跨步骤共享的可变状态（不写 SharedData、不收诊断账本），
    /// 因此不需要一个每拍 <c>Reset()</c> 的上下文实例；唯一跨拍复用的是计时槽
    /// <see cref="StepTiming"/> 数组（只在开启计时时存在，每拍原地覆写）。</para>
    /// </summary>
    internal sealed class StaticPipelineFastPath<TContext>
    {
        private readonly Step<TContext>[] _steps;
        private readonly StepTiming[]? _timings;
        private readonly Action<TContext>? _onBeforeStep;
        private readonly Action<TContext, string>? _onAfterStep;
        private readonly Action<TContext, string, Exception>? _onStepError;

        public StaticPipelineFastPath(
            IReadOnlyList<Step<TContext>> steps,
            Action<TContext>? onBeforeStep,
            Action<TContext, string>? onAfterStep,
            Action<TContext, string, Exception>? onStepError,
            bool enableTiming)
        {
            _steps = new Step<TContext>[steps.Count];
            for (var i = 0; i < _steps.Length; i++)
                _steps[i] = steps[i];

            _onBeforeStep = onBeforeStep;
            _onAfterStep = onAfterStep;
            _onStepError = onStepError;
            _timings = enableTiming ? new StepTiming[_steps.Length] : null;
        }

        /// <summary>直通执行一拍；成功拍只产出 <see cref="PipelineResult"/> 本身（错误容器只在失败时分配）。</summary>
        public PipelineResult Execute(TContext context)
        {
            var timings = _timings;
            List<StepError>? errors = null;
            var fatalFailure = false;
            var executed = 0;

            for (var i = 0; i < _steps.Length; i++)
            {
                ref readonly var step = ref _steps[i];
                var skipped = false;
                var failed = false;
                var start = timings is null ? 0L : Stopwatch.GetTimestamp();

                if (step.CanExecute is { } canExecute && !canExecute(context))
                {
                    skipped = true;
                }
                else
                {
                    try
                    {
                        _onBeforeStep?.Invoke(context);
                        step.Execute(context);
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        fatalFailure |= step.IsFatal;
                        (errors ??= new List<StepError>(2)).Add(new StepError(step.Name, ex, step.IsFatal));
                        NotifyError(context, step.Name, ex);
                    }

                    if (!failed)
                        NotifyAfter(context, step.Name);
                }

                if (timings is not null)
                    timings[i] = new StepTiming(step.Name, Stopwatch.GetElapsedTime(start), !failed, skipped);

                executed = i + 1;
                if (fatalFailure)
                    break;
            }

            if (fatalFailure && timings is not null)
            {
                // 中止后未执行的步骤：与 BlockRunner 路径「无对应诊断」一致，记为 0 耗时、非跳过。
                for (var i = executed; i < _steps.Length; i++)
                    timings[i] = new StepTiming(_steps[i].Name, TimeSpan.Zero, false);
            }

            if (errors is null)
                return PipelineResult.Success(timings);

            return fatalFailure
                ? PipelineResult.Failed(errors, timings)
                : PipelineResult.PartialSuccess(errors, timings);
        }

        private void NotifyError(TContext context, string stepName, Exception error)
        {
            if (_onStepError is null)
                return;

            try
            {
                _onStepError(context, stepName, error);
            }
            catch
            {
                // 与 StaticStepBlock.TryNotifyError 同口径：钩子异常只记账，不翻转步骤结果。
            }
        }

        private void NotifyAfter(TContext context, string stepName)
        {
            if (_onAfterStep is null)
                return;

            try
            {
                _onAfterStep(context, stepName);
            }
            catch
            {
                // 同上：钩子异常不翻转步骤结果。
            }
        }
    }
}
