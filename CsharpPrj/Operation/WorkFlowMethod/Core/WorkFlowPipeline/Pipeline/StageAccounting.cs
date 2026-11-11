using IPipelineContext = Modules.Pipeline.IPipelineContext;

namespace WorkflowExecution.Pipeline
{
    /// <summary>
    /// 阶段记账的唯一入口。
    /// 凡是消费方会读取 <see cref="IPipelineContext.StageSuccess"/> / <see cref="IPipelineContext.GetStageSuccess"/>
    /// 的路径，阶段都必须经由此处写入成败；不允许「不写账本」被解释成成功。
    /// </summary>
    public static class StageAccounting
    {
        /// <summary>NodeExecution 初始化阶段名。</summary>
        public const string NodeExecutionStageName = "NodeExecution";

        /// <summary>单步节点执行账本键（每轮由 NodeExecutionStepSkeleton 写入）。</summary>
        public const string NodeExecutionStepKey = "NodeExecution.Step";

        public static void Report(IPipelineContext? context, string stageName, bool success, string? error = null)
        {
            context?.SetStageResult(stageName, success, error);
        }

        public static void Success(IPipelineContext? context, string stageName)
            => Report(context, stageName, true);

        public static void Fail(IPipelineContext? context, string stageName, string error)
            => Report(context, stageName, false, error);
    }
}
