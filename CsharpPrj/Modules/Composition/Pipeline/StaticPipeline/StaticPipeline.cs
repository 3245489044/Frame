
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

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

        // 稳态直通（见 StaticPipelineFastPath）：静态 + 无真异步 + 无策略，三条在构造期即成立，
        // 所以正常拍永不走 BlockRunner；只有并发重入这一异常情形退回一次性块图构建。
        private readonly StaticPipelineFastPath<TContext> _fastPath;
        private int _executing;

        // 计时开关只影响「是否产出 StepTiming 列表」；耗时来源是步骤自身的 Stopwatch.GetTimestamp 差值，
        // 不再经 BlockRunner 的诊断（旧 PipelineStopwatch 无读取方，纯冗余）。
        private readonly bool _enableTiming;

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
            _enableTiming = enableTiming;

            if (_steps.Count == 0)
                throw new ArgumentException("至少需要一个步骤", nameof(steps));

            _fastPath = new StaticPipelineFastPath<TContext>(
                _steps, _onBeforeStep, _onAfterStep, _onStepError, _enableTiming);
        }

        public int StepCount => _steps.Count;

        public IReadOnlyList<Step<TContext>> Steps => _steps;

        public PipelineResult Execute(TContext context)
        {
            // 稳态路径：直通循环（零每拍上下文/块/策略/Task 分配）。
            // 并发重入时不进直通（直通无重入保护），退回一次性块图构建。
            if (Interlocked.CompareExchange(ref _executing, 1, 0) == 0)
            {
                try
                {
                    return _fastPath.Execute(context);
                }
                finally
                {
                    Interlocked.Exchange(ref _executing, 0);
                }
            }

            return PipelineExecutor.Execute(
                _steps,
                context,
                _onBeforeStep,
                _onAfterStep,
                _onStepError,
                _enableTiming);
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
