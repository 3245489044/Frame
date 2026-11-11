#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Modules.Pipeline.StaticPipeline
{
    public delegate bool StepCanExecute<TContext>(TContext context);

    /// <summary>
    /// 兼容入口：执行体全部委托 <see cref="StaticPipelineKernel"/>（唯一循环 = BlockRunner）。
    /// </summary>
    internal static class PipelineExecutor
    {
        public static PipelineResult Execute<TContext>(
            IReadOnlyList<Step<TContext>> steps,
            TContext context,
            Action<TContext>? onBeforeStep,
            Action<TContext, string>? onAfterStep,
            Action<TContext, string, Exception>? onStepError,
            bool enableTiming = false)
            => StaticPipelineKernel.Execute(
                steps, context, onBeforeStep, onAfterStep, onStepError, enableTiming);

        /// <summary>执行预构建块图（块对象跨拍复用；上下文已由调用方绑定）。</summary>
        public static PipelineResult ExecutePrebuilt(
            IReadOnlyList<BasicMethod.Block.IBlock> blocks,
            string[] stepNames,
            bool enableTiming = false)
            => StaticPipelineKernel.ExecutePrebuilt(blocks, stepNames, enableTiming);

        public static Task<PipelineResult> ExecuteAsync<TContext>(
            IReadOnlyList<AsyncStep<TContext>> steps,
            TContext context,
            Func<TContext, Task>? onBeforeStep,
            Func<TContext, string, Task>? onAfterStep,
            Func<TContext, string, Exception, Task>? onStepError,
            bool enableTiming = false)
            => StaticPipelineKernel.ExecuteAsync(
                steps, context, onBeforeStep, onAfterStep, onStepError, enableTiming);
    }
}
