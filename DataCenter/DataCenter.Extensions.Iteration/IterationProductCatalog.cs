using DataCenter.Protocol.Dataflow;

namespace DataCenter.Extensions.Iteration;

/// <summary>Iteration 产品键（**唯一规范键表**：产品 Id / 层 Id 禁在调用点手写）。</summary>
public static class IterationProductIds
{
    public const string Workflow = "iteration.workflow";
    public const string Plan = "iteration.plan";
    public const string Step = "iteration.step";
    public const string ContextFrame = "iteration.context.frame";
    public const string ChangeSet = "iteration.changeset";
    public const string ChangeJournal = "iteration.change.journal";
    public const string VerifyReport = "iteration.verify.report";
    public const string GoalVerdict = "iteration.goal.verdict";
    public const string CostLedger = "iteration.cost.ledger";

    /// <summary>全部产品键（声明序）。</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Workflow, Plan, Step, ContextFrame, ChangeSet, ChangeJournal, VerifyReport, GoalVerdict, CostLedger,
    };
}

/// <summary>Iteration 层 Id（层级轴实例；层是数据不是类型）。</summary>
public static class IterationLevels
{
    public const string Workflow = "workflow";
    public const string Step = "step";
    public const string Context = "context";
    public const string Change = "change";
    public const string Verify = "verify";
    public const string Goal = "goal";
    public const string Cost = "cost";

    /// <summary>全部层 Id。</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Workflow, Step, Context, Change, Verify, Goal, Cost,
    };
}

/// <summary>
/// Iteration 数据产品声明（设计 §4.3 唯一落点）：产品 = 契约（Id / 角色 / 阶段 / 版本 / 幂等键 / 上游）。
/// <para>纪律：幂等键表达式只由稳定身份分量组成；缺分量即装配期红（见 <see cref="IterationDeclarationGraph.Validate"/>）。</para>
/// </summary>
public static class IterationProductCatalog
{
    /// <summary>全部产品声明（声明序 = 设计 §4.3 表序）。</summary>
    public static IReadOnlyList<ProductDeclaration> Products { get; } = new[]
    {
        Product(
            IterationProductIds.Workflow, IterationLevels.Workflow, ProductRoles.Source, ProductStages.Raw,
            "workflow_id|goal_key|instance_seq",
            ["state", "instanceSeq", "planVersion", "goalKey"]),

        Product(
            IterationProductIds.Plan, IterationLevels.Workflow, ProductRoles.Transform, ProductStages.Normalized,
            "workflow_id|plan_digest",
            ["steps", "edges", "planDigest"],
            dependsOn: [IterationProductIds.Workflow]),

        Product(
            IterationProductIds.Step, IterationLevels.Step, ProductRoles.Source, ProductStages.Raw,
            "workflow_id|step_key|input_digest|declaration_version",
            ["ok", "outputRef", "elapsedMs", "tokensIn", "tokensOut"],
            dependsOn: [IterationProductIds.Plan]),

        Product(
            IterationProductIds.ContextFrame, IterationLevels.Context, ProductRoles.Derived, ProductStages.Derived,
            "frame_digest",
            ["refs", "selectors", "digest", "renderedRef", "dropped"],
            dependsOn: [IterationProductIds.Step]),

        Product(
            IterationProductIds.ChangeSet, IterationLevels.Change, ProductRoles.Source, ProductStages.Raw,
            "goal_key|target_digest|intent",
            ["targets", "rationale", "changeSetId"],
            dependsOn: [IterationProductIds.ContextFrame]),

        Product(
            IterationProductIds.ChangeJournal, IterationLevels.Change, ProductRoles.Source, ProductStages.Raw,
            "change_set_id|base_fingerprint",
            ["applied", "conflicts", "fileFingerprints"],
            dependsOn: [IterationProductIds.ChangeSet]),

        Product(
            IterationProductIds.VerifyReport, IterationLevels.Verify, ProductRoles.Derived, ProductStages.Derived,
            "plan_digest|build_id|test_digest",
            ["build", "test", "gate", "failures"],
            dependsOn: [IterationProductIds.ChangeJournal]),

        Product(
            IterationProductIds.GoalVerdict, IterationLevels.Goal, ProductRoles.Derived, ProductStages.Derived,
            "goal_key|report_digest",
            ["verdict", "unmet"],
            dependsOn: [IterationProductIds.VerifyReport]),

        Product(
            IterationProductIds.CostLedger, IterationLevels.Cost, ProductRoles.Derived, ProductStages.Derived,
            "workflow_id|step_key",
            ["tokensIn", "tokensOut", "cost", "byTier"],
            dependsOn: [IterationProductIds.Step]),
    };

    /// <summary>按产品 Id 取声明（未登记 ⇒ null；调用方须显式处置）。</summary>
    public static ProductDeclaration? Find(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
        {
            return null;
        }

        foreach (var product in Products)
        {
            if (string.Equals(product.ProductId, productId, StringComparison.Ordinal))
            {
                return product;
            }
        }

        return null;
    }

    /// <summary>全部层声明（层 Id → 实体类型；包含边族固定 = structure.owns）。</summary>
    public static IReadOnlyList<LevelDeclaration> Levels { get; } = new[]
    {
        Level(IterationLevels.Workflow, "IterationWorkflow"),
        Level(IterationLevels.Step, "IterationStep"),
        Level(IterationLevels.Context, "IterationContextFrame"),
        Level(IterationLevels.Change, "IterationChange"),
        Level(IterationLevels.Verify, "IterationVerifyReport"),
        Level(IterationLevels.Goal, "IterationGoalVerdict"),
        Level(IterationLevels.Cost, "IterationCostLedger"),
    };

    /// <summary>出字段名集（边端点闭合判据用）。</summary>
    public static IReadOnlyList<string> OutFieldNames(ProductDeclaration product)
        => product.OutFields.Select(field => field.Name).ToArray();

    private static ProductDeclaration Product(
        string productId,
        string levelId,
        string role,
        string stage,
        string idempotencyKey,
        string[] outFields,
        string[]? dependsOn = null)
        => new(
            ProductId: productId,
            LevelId: levelId,
            Role: role,
            InFields: Array.Empty<FieldSpec>(),
            OutFields: outFields.Select(name => new FieldSpec(name)).ToArray(),
            IdempotencyKey: idempotencyKey,
            Version: 1,
            Stage: stage,
            Compatibility: ProductCompatibility.Backward,
            DependsOn: dependsOn);

    private static LevelDeclaration Level(string levelId, string entityType)
        => new(levelId, entityType, ContainsEdgeFamily: DataEdgeKinds.StructureOwns);
}
