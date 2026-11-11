
#nullable enable
using System;
using System.Collections.Generic;

namespace Modules.Pipeline.StaticPipeline
{

    public readonly record struct Step<TContext>(
        string Name,
        Action<TContext> Execute,
        bool IsFatal = true,
        StepCanExecute<TContext>? CanExecute = null);


    public class StaticPipeline<TContext>
    {
        private readonly IReadOnlyList<Step<TContext>> _steps;
        private readonly Action<TContext>? _onBeforeStep;
        private readonly Action<TContext, string>? _onAfterStep;
        private readonly Action<TContext, string, Exception>? _onStepError;

        // 计时缓冲只在构造时分配一次：逐步骤计时常开后，每拍 new 一个 Stopwatch 会变成
        // 稳定的每拍分配。复用同一实例（管线本身单线程推进），每拍只做一次 Reset。
        private readonly PipelineStopwatch? _stopwatch;

        public StaticPipeline(
            IEnumerable<Step<TContext>> steps,
            Action<TContext>? onBeforeStep = null,
            Action<TContext, string>? onAfterStep = null,
            Action<TContext, string, Exception>? onStepError = null,
            bool enableTiming = false)
        {
            _steps = new List<Step<TContext>>(steps ?? throw new ArgumentNullException(nameof(steps)))
                .AsReadOnly();
            _onBeforeStep = onBeforeStep;
            _onAfterStep = onAfterStep;
            _onStepError = onStepError;
            _stopwatch = enableTiming ? new PipelineStopwatch() : null;

            if (_steps.Count == 0)
                throw new ArgumentException("至少需要一个步骤", nameof(steps));
        }

        public int StepCount => _steps.Count;

        public IReadOnlyList<Step<TContext>> Steps => _steps;

        public PipelineResult Execute(TContext context)
        {
            _stopwatch?.Reset();

            return PipelineExecutor.Execute(
                _steps,
                context,
                _onBeforeStep,
                _onAfterStep,
                _onStepError,
                _stopwatch);
        }

        public void ExecuteOrThrow(TContext context)
        {
            var result = Execute(context);

            if (result.IsSuccess)
                return;

            if (result.HasFatalErrors)
            {
                var fatal = result.FirstFatalError!;
                throw new StepExecutionException(fatal.StepName, fatal.Exception);
            }

            // E4：非致命错误也必须可观测（“OrThrow”契约覆盖 PartialSuccess）。
            var first = result.FirstError;
            if (first is not null)
                throw new StepExecutionException(first.StepName, first.Exception);

            throw new StepExecutionException("Pipeline", new InvalidOperationException("管线未成功完成。"));
        }
    }
}
