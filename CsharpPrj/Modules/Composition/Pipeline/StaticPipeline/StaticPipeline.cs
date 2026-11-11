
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

        // 块图跨拍复用：每拍只重绑上下文，不重建 List/块对象（并发重入时退回一次性构建）。
        private readonly IReadOnlyList<BasicMethod.Block.IBlock> _cachedBlocks;
        private readonly string[] _cachedNames;
        private readonly Action<TContext> _bindContext;
        private int _executing;

        // 计时开关只影响「是否产出 StepTiming 列表」；耗时来源是 BlockRunner 的诊断，
        // 管线不再自己维护秒表（旧 PipelineStopwatch 无读取方，纯冗余）。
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

            var blocks = new List<BasicMethod.Block.IBlock>(_steps.Count);
            _cachedNames = new string[_steps.Count];
            var binders = new List<Action<TContext>>(_steps.Count);
            for (var i = 0; i < _steps.Count; i++)
            {
                var block = new StaticStepBlock<TContext>(
                    _steps[i], default!, _onBeforeStep, _onAfterStep, _onStepError);
                blocks.Add(block);
                binders.Add(block.Bind);
                _cachedNames[i] = _steps[i].Name;
            }

            _cachedBlocks = blocks;
            _bindContext = context =>
            {
                for (var i = 0; i < binders.Count; i++)
                    binders[i](context);
            };
        }

        public int StepCount => _steps.Count;

        public IReadOnlyList<Step<TContext>> Steps => _steps;

        public PipelineResult Execute(TContext context)
        {
            // 稳态路径：复用块图（零每拍 List/块分配）。并发重入时不碰共享块，退回一次性构建。
            if (Interlocked.CompareExchange(ref _executing, 1, 0) == 0)
            {
                try
                {
                    _bindContext(context);
                    return PipelineExecutor.ExecutePrebuilt(_cachedBlocks, _cachedNames, _enableTiming);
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
