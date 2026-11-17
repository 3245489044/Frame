namespace WorkflowExecution.Iteration.Stages;

/// <summary>
/// PostProcessing 段：读取验证报告并给出目标裁决三态（未知事实 ⇒ <c>Decidable=false</c>，不压成通过）。
/// <para>
/// 变更日志不参与目标判据（判据只认结构事实），故本段只消费 <c>iteration.verify.report</c>；
/// 缺失报告的判据一律记为 null，由 <see cref="IterationGoalEvaluator"/> 表达为不可判。
/// </para>
/// </summary>
public sealed class IterationPostProcessingStageHandler : IIterationStageHandler
{
    public Task<ExecutionResult> ExecuteAsync(
        TConfig.IExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            var report = context.Items.TryGetValue(IterationContextKeys.VerifyReport, out var raw)
                && raw is IterationVerifyReport typed
                    ? typed
                    : null;

            var spec = IterationGoalSpecCatalog.Default;
            var facts = new Dictionary<string, bool?>(StringComparer.Ordinal);
            foreach (var criterion in spec.Criteria)
            {
                facts[criterion] = report is not null
                    && report.Results.TryGetValue(criterion, out var value)
                        ? value
                        : null;
            }

            var verdict = IterationGoalEvaluator.Evaluate(spec, facts);
            context.Items[IterationContextKeys.GoalVerdict] = verdict;

            return Task.FromResult(ExecutionResult.Success(null));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ExecutionResult.Failure($"PostProcessing 失败：{ex.Message}", ex));
        }
    }
}
