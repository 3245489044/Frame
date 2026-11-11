
#nullable enable
using System;

namespace Modules.Pipeline.StaticPipeline
{

    /// <summary>
    /// 单步耗时记录。值类型：每拍固定产出 N 条（帧循环 N=8），做成类就是每拍 N 次堆分配。
    /// </summary>
    public readonly struct StepTiming
    {
        public string StepName { get; }

        public TimeSpan Elapsed { get; }

        public bool IsSuccess { get; }

        public bool IsSkipped { get; }

        public StepTiming(string stepName, TimeSpan elapsed, bool isSuccess, bool isSkipped = false)
        {
            StepName = stepName ?? throw new ArgumentNullException(nameof(stepName));
            Elapsed = elapsed;
            IsSuccess = isSuccess;
            IsSkipped = isSkipped;
        }

        public override string ToString()
            => IsSkipped
                ? $"[SKIP] {StepName} ({Elapsed.TotalMilliseconds:F1}ms)"
                : IsSuccess
                    ? $"[OK]   {StepName} ({Elapsed.TotalMilliseconds:F1}ms)"
                    : $"[FAIL] {StepName} ({Elapsed.TotalMilliseconds:F1}ms)";
    }
}


