using DataCenter.Protocol.Dataflow;

namespace DataCenter.Extensions.Iteration;

/// <summary>
/// Iteration 边声明（设计 §4.4）：只用四族中的三族静态声明。
/// <para>
/// <c>control.sequence</c> 不在此静态登记：步骤宽度由实例 <c>ExecutionPlan</c> 决定，
/// 静态自环（step→step）不构成可判依赖；顺序边由执行面在运行期以 observed 断言登记。
/// </para>
/// </summary>
public static class IterationEdgeCatalog
{
    /// <summary>全部声明边（断言恒 = Declared）。</summary>
    public static IReadOnlyList<EdgeDeclaration> Edges { get; } = new[]
    {
        // 组成：工作流拥有 计划 / 步骤 / 目标裁决
        Owns(IterationProductIds.Workflow, IterationProductIds.Plan),
        Owns(IterationProductIds.Workflow, IterationProductIds.Step),
        Owns(IterationProductIds.Workflow, IterationProductIds.GoalVerdict),

        // 字段级派生：步骤 → 上下文帧 → 变更 → 日志 → 验证 → 目标裁决
        // （DP4/D05：data.* 边必须闭合到目标产品的出字段，否则合成器判红并连带丢掉整图合成）
        Derives(IterationProductIds.Step, IterationProductIds.ContextFrame, ["refs"]),
        Derives(IterationProductIds.ContextFrame, IterationProductIds.ChangeSet, ["targets"]),
        Derives(IterationProductIds.ChangeJournal, IterationProductIds.VerifyReport,
            ["build", "test", "gate", "failures"]),
        Derives(IterationProductIds.VerifyReport, IterationProductIds.GoalVerdict, ["verdict", "unmet"]),

        // 聚合：步骤 → 成本台账 / 目标裁决
        Aggregates(IterationProductIds.Step, IterationProductIds.CostLedger, ["tokensIn", "tokensOut"]),
        Aggregates(IterationProductIds.Step, IterationProductIds.GoalVerdict, ["verdict"]),
    };

    private static EdgeDeclaration Owns(string from, string to)
        => new(from, to, DataEdgeKinds.StructureOwns, Array.Empty<string>(), Array.Empty<string>());

    private static EdgeDeclaration Derives(string from, string to, string[] toFields)
        => new(from, to, DataEdgeKinds.Derives, Array.Empty<string>(), toFields);

    private static EdgeDeclaration Aggregates(string from, string to, string[] toFields)
        => new(from, to, DataEdgeKinds.Aggregates, Array.Empty<string>(), toFields);
}
