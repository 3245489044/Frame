
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Pipeline.StaticPipeline
{

    public enum PipelineResultStatus
    {
        Success,

        PartialSuccess,

        Failed,

        Aborted
    }


    public class StepError
    {
        public string StepName { get; }

        public Exception Exception { get; }

        public bool IsFatal { get; }

        public StepError(string stepName, Exception exception, bool isFatal = true)
        {
            StepName = stepName ?? throw new ArgumentNullException(nameof(stepName));
            Exception = exception ?? throw new ArgumentNullException(nameof(exception));
            IsFatal = isFatal;
        }

        public override string ToString()
            => $"[{(IsFatal ? "FATAL" : "ERROR")}] Step '{StepName}': {Exception.Message}";
    }


    public class PipelineResult
    {
        public PipelineResultStatus Status { get; }

        public bool IsSuccess => Status == PipelineResultStatus.Success;

        public bool IsPartialSuccess => Status == PipelineResultStatus.PartialSuccess;

        public bool IsFailed => Status == PipelineResultStatus.Failed;

        public IReadOnlyList<StepError> Errors { get; }

        private static readonly IReadOnlyList<StepError> NoErrors = Array.Empty<StepError>();

        public bool HasErrors => Errors.Count > 0;

        public bool HasFatalErrors { get; }

        /// <summary>
        /// 本次执行的逐步耗时（未开启计时时为 null）。
        /// <para><b>契约：每次执行新建，调用方不得跨拍缓存这个引用</b>——下一次 Execute 会给出新的实例，
        /// 旧引用不保证仍反映当前帧。需要长期保存请自行拷贝数值（这是为了每拍不重复分配计时容器）。</para>
        /// </summary>
        public IReadOnlyList<StepTiming>? Timings { get; }

        public TimeSpan? TotalElapsed
        {
            get
            {
                if (Timings == null || Timings.Count == 0)
                    return null;

                long totalTicks = 0;
                foreach (var t in Timings)
                    totalTicks += t.Elapsed.Ticks;
                return TimeSpan.FromTicks(totalTicks);
            }
        }


        private PipelineResult(
            PipelineResultStatus status,
            List<StepError>? errors = null,
            IReadOnlyList<StepTiming>? timings = null)
        {
            Status = status;
            Errors = errors?.AsReadOnly() ?? NoErrors;
            HasFatalErrors = errors?.Exists(e => e.IsFatal) ?? false;
            Timings = timings;
        }

        public static PipelineResult Success(IReadOnlyList<StepTiming>? timings = null)
            => new(PipelineResultStatus.Success, timings: timings);

        public static PipelineResult PartialSuccess(
            List<StepError>? errors,
            IReadOnlyList<StepTiming>? timings = null)
            => new(PipelineResultStatus.PartialSuccess, errors, timings);

        public static PipelineResult Failed(
            List<StepError>? errors,
            IReadOnlyList<StepTiming>? timings = null)
            => new(PipelineResultStatus.Failed, errors, timings);

        public static PipelineResult Aborted(
            List<StepError>? errors = null,
            IReadOnlyList<StepTiming>? timings = null)
            => new(PipelineResultStatus.Aborted, errors, timings);

        public StepError? FirstFatalError
            => Errors.FirstOrDefault(e => e.IsFatal);

        public StepError? FirstError
            => Errors.Count > 0 ? Errors[0] : null;

        public StepTiming? GetTiming(string stepName)
        {
            if (Timings is null)
                return null;

            foreach (var timing in Timings)
            {
                if (timing.StepName == stepName)
                    return timing;
            }

            return null;
        }

        public override string ToString()
        {
            var timingInfo = TotalElapsed.HasValue
                ? $" ({TotalElapsed.Value.TotalMilliseconds:F1}ms)"
                : "";

            return Status switch
            {
                PipelineResultStatus.Success => $"Success{timingInfo}",
                PipelineResultStatus.PartialSuccess
                    => $"PartialSuccess{timingInfo} ({Errors.Count} non-fatal errors)",
                PipelineResultStatus.Failed
                    => $"Failed{timingInfo} ({Errors.Count} errors, {Errors.Count(e => e.IsFatal)} fatal)",
                PipelineResultStatus.Aborted
                    => $"Aborted{timingInfo} ({Errors.Count} errors)",
                _ => Status.ToString()
            };
        }
    }
}
