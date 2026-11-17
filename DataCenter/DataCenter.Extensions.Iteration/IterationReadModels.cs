using DataCenter.Core.ReadModel;
using DataCenter.Protocol.Projection;

namespace DataCenter.Extensions.Iteration;

/// <summary>
/// Iteration 读模型声明（设计 §4.5）：五个模型 = 状态 / 步骤账本 / 计划解析 / 上下文帧 / 目标裁决。
/// <para>
/// 纪律：① 版本源在声明处选定，投影器不得自带版本；② 投影器只做「源 → DTO」，不取缓存、不看版本；
/// ③ 源未接通时返回 <see cref="ReadOutcomeKind.NotAttached"/>（带诊断），不得伪造空值或 Ok。
/// </para>
/// </summary>
public static class IterationReadModels
{
    /// <summary>Iteration 槽位源键（与 <c>IRuntimeSlotPartition("iteration")</c> 对齐）。</summary>
    public const string SlotSource = "Slot.iteration";

    /// <summary>全部读模型声明（声明序 = 设计 §4.5 表序）。</summary>
    public static IReadOnlyList<ReadModelSpec> Specs { get; } = new[]
    {
        ReadModelSpec.Create(
            "iteration.instance.state",
            new[] { SlotSource },
            ReadModelVersionMode.Event,
            args: new[] { "workflowId" }),

        ReadModelSpec.Create(
            "iteration.step.ledger",
            new[] { SlotSource },
            ReadModelVersionMode.Event,
            args: new[] { "workflowId", "stepKey" }),

        ReadModelSpec.Create(
            "iteration.plan.resolved",
            new[] { SlotSource },
            ReadModelVersionMode.Declared,
            args: new[] { "workflowId" }),

        ReadModelSpec.Create(
            "iteration.context.frame",
            new[] { SlotSource },
            ReadModelVersionMode.GraphMembership,
            args: new[] { "frameDigest" }),

        ReadModelSpec.Create(
            "iteration.goal.verdict",
            new[] { SlotSource },
            ReadModelVersionMode.GraphMembership,
            args: new[] { "goalKey" }),
    };

    /// <summary>
    /// 注册全部读模型（装配期单点调用）。
    /// </summary>
    /// <param name="registry">读模型注册表（宿主唯一实例）。</param>
    /// <param name="versionProbe">版本探针（Event / GraphMembership / Declared 版本源必填）。</param>
    public static void RegisterAll(ReadModelRegistry registry, Func<object, long> versionProbe)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(versionProbe);

        foreach (var spec in Specs)
        {
            registry.Register(spec, new UnwiredIterationProjector(spec.ModelId), versionProbe);
        }
    }

    /// <summary>
    /// 未接通投影器：行源尚未装配 ⇒ NotAttached（可见诊断）；接通真实源时替换本类型，
    /// 不改声明、不改注册入口。
    /// </summary>
    private sealed class UnwiredIterationProjector : IReadModelProjector
    {
        private readonly string _modelId;

        public UnwiredIterationProjector(string modelId) => _modelId = modelId;

        public Task<ReadOutcome<object>> ProjectAsync(ReadModelContext context, CancellationToken cancellationToken)
            => Task.FromResult(ReadOutcome<object>.NotAttached(
                $"读模型 '{_modelId}' 的源 '{SlotSource}' 尚未装配（Iteration 行源接线待 P2）"));
    }
}
