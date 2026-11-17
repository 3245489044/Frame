using WorkflowExecution.Pipeline;

namespace WorkflowExecution.Iteration;

/// <summary>
/// 阶段失败姿态（设计 §5.1）—— 每段的失败处置口径由声明固定，运行期不得自解释。
/// </summary>
public enum IterationFailurePosture
{
    /// <summary>建实例/目标不明即停（Initialization / PreProcessing）。</summary>
    FailFast = 0,

    /// <summary>步骤级回填，不整轮重跑（Execution）。</summary>
    StepBackfill = 1,

    /// <summary>可重放，只重放失败分区（PostProcessing）。</summary>
    Replayable = 2,

    /// <summary>记录不阻断（Finalization）。</summary>
    RecordOnly = 3,
}

/// <summary>
/// 一个 Iteration 阶段槽位：复用 Pipeline 的既有阶段名（不新增阶段名），只补「序 + 失败姿态 + 注入面」。
/// </summary>
/// <param name="Name">阶段名（必须 ∈ <see cref="PipelineStageNames.AllStages"/>）。</param>
/// <param name="Order">管线序（与 <see cref="PipelineStageNames"/> 的固定序一致）。</param>
/// <param name="FailurePosture">失败姿态。</param>
/// <param name="InjectedByIteration">
/// 是否由 Iteration 经 <c>CentralPipeline(additionalStages)</c> 注入。
/// 当前四个语义段（Initialization / PreProcessing / PostProcessing / Finalization）由本层注入；
/// <c>Execution</c> 仍由 <c>CentralPipeline</c> 自带并独占消费 ExecutionPlan。
/// </param>
public sealed record IterationStageSlot(
    string Name,
    float Order,
    IterationFailurePosture FailurePosture,
    bool InjectedByIteration);

/// <summary>
/// Iteration 阶段目录（**唯一阶段口径**）：把「管线五段」与「失败姿态 / 注入面」收口为数据。
/// <para>
/// 纪律：① 不新增阶段名（<see cref="PipelineStageNames"/> 是唯一词表）；
/// ② <c>Execution</c> 的输入恒为 <c>context.Items["ExecutionPlan"]</c>，由 <c>CentralPipeline</c> 独占消费；
/// ③ 四段（Initialization / PreProcessing / PostProcessing / Finalization）由本层注入，
/// <c>CentralPipeline</c> 合并时按名去重（注入方覆盖）；
/// ④ 本目录只被装配期读，不持有运行态。
/// </para>
/// </summary>
public static class IterationStageCatalog
{
    /// <summary>全部阶段槽位（声明序 = 管线序）。</summary>
    public static readonly IReadOnlyList<IterationStageSlot> Slots = new[]
    {
        new IterationStageSlot(PipelineStageNames.Initialization, 0, IterationFailurePosture.FailFast, true),
        new IterationStageSlot(PipelineStageNames.PreProcessing, 1, IterationFailurePosture.FailFast, true),
        new IterationStageSlot(PipelineStageNames.Execution, 2, IterationFailurePosture.StepBackfill, false),
        new IterationStageSlot(PipelineStageNames.PostProcessing, 3, IterationFailurePosture.Replayable, true),
        new IterationStageSlot(PipelineStageNames.Finalization, 4, IterationFailurePosture.RecordOnly, true),
    };

    /// <summary>按阶段名取槽位（未登记 ⇒ fail-fast：阶段名漂移必须是装配错误）。</summary>
    public static IterationStageSlot Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        foreach (var slot in Slots)
        {
            if (string.Equals(slot.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return slot;
            }
        }

        throw new InvalidOperationException(
            $"未登记的 Iteration 阶段 '{name}'（合法值: {string.Join(",", PipelineStageNames.AllStages)}）");
    }

    /// <summary>本层需经 <c>additionalStages</c> 注入的槽位（当前 = 四段；Execution 除外）。</summary>
    public static IReadOnlyList<IterationStageSlot> InjectedSlots
    {
        get
        {
            var injected = new List<IterationStageSlot>(4);
            foreach (var slot in Slots)
            {
                if (slot.InjectedByIteration)
                {
                    injected.Add(slot);
                }
            }

            return injected;
        }
    }
}
