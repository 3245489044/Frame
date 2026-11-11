
using Modules.Pipeline;

namespace WorkFlowMethod.Output.Stages;

public abstract class OutputStageBase : IPipelineStage
{
    public abstract string Name { get; }

    public abstract int Order { get; }

    public abstract bool IsFatal { get; }

    protected static OutputWriteContext? TryGetContext(object input, ErrorCollector errors, string stageName)
    {
        if (input is OutputWriteContext ctx)
            return ctx;

        errors.Add($"{stageName}_INVALID_INPUT",
            $"{stageName} 期望输入类型为 OutputWriteContext，实际为 {input?.GetType().Name}",
            ErrorLevel.Fatal);
        return null;
    }

    protected abstract object? ExecuteCore(OutputWriteContext ctx, ErrorCollector errors, PipelineContext context);

    public object? Process(object input, ErrorCollector errors, PipelineContext context)
    {
        var ctx = TryGetContext(input, errors, Name);
        if (ctx == null)
        {
            // 经统一入口记账：消费方（OutputPipelineRunner）读取的 StageSuccess 不再恒空。
            WorkflowExecution.Pipeline.StageAccounting.Fail(context, Name, $"{Name} 输入类型不是 OutputWriteContext");
            return null;
        }

        try
        {
            var result = ExecuteCore(ctx, errors, context);
            var success = result != null;
            var error = success ? null : $"{Name} 返回 null";

            // 同时写入业务上下文（OutputPipelineRunner 读取处）与管线上下文（PipelineResult.Context）。
            WorkflowExecution.Pipeline.StageAccounting.Report(ctx, Name, success, error);
            WorkflowExecution.Pipeline.StageAccounting.Report(context, Name, success, error);

            return result;
        }
        catch (Exception ex)
        {
            WorkflowExecution.Pipeline.StageAccounting.Fail(ctx, Name, $"{Name} 抛出异常: {ex.Message}");
            WorkflowExecution.Pipeline.StageAccounting.Fail(context, Name, $"{Name} 抛出异常: {ex.Message}");
            throw;
        }
    }
}
