using System;

namespace UniversalWorkflowFramework.StorageFramework.Delete;

/// <summary>
/// 破坏性动作的完成证据种类（二值完成判据 + 两类拒绝；不可由 bool / 数值反推）。
/// <para>层无关共享内核：删除（fabric）与状态迁移（任务池提交）共用同一值域，禁第二套词表。</para>
/// </summary>
public enum DeleteCompletionKind
{
    /// <summary>删除后探针不存在（物理删除；不要求版本前进）。</summary>
    AbsentAfterDelete = 0,

    /// <summary>行仍存在但版本前进（逻辑删除/墓碑/状态迁移落库）。</summary>
    RevisionAdvanced,

    /// <summary>行仍存在、载体无版本轴，但目标状态已被回读命中（状态迁移的唯一替代证据；删除意图不适用）。</summary>
    StateObserved,

    /// <summary>请求被拒绝（守卫/键不可解析/级联失败）。</summary>
    Rejected,

    /// <summary>已执行但完成不能成立（见 <see cref="CompletionReasonCodes"/> 的受控原因码）。</summary>
    NotApplied,
}

/// <summary>完成证据（唯一完成模型）：种类 + 可复算原因码 + 前后版本。</summary>
public sealed record DeleteCompletion(
    DeleteCompletionKind Kind, string? ReasonCode = null, long Before = 0, long After = 0)
{
    /// <summary>完成成立（AbsentAfterDelete ∨ RevisionAdvanced ∨ StateObserved）——唯一判据定义点。</summary>
    public bool IsComplete => Kind is DeleteCompletionKind.AbsentAfterDelete
        or DeleteCompletionKind.RevisionAdvanced
        or DeleteCompletionKind.StateObserved;
}

/// <summary>完成判定意图：同一判定表覆盖两条破坏性动作（删除 / 状态迁移）。</summary>
public enum CompletionIntent
{
    /// <summary>删除：行必须消失，或版本前进（墓碑）；无版本轴且行仍在 ⇒ 无法证明生效。</summary>
    Delete = 0,

    /// <summary>状态迁移（Pause/Resume/Cancel）：版本前进，或目标状态已回读命中（含幂等重放）。</summary>
    StateTransition = 1,
}

/// <summary>完成原因码（唯一词表；禁各层手写同义串）。</summary>
public static class CompletionReasonCodes
{
    /// <summary>删除后探针不存在（物理删除）。</summary>
    public const string VerifiedAbsent = "verified-absent";

    /// <summary>版本前进（逻辑删除/墓碑/状态迁移落库）。</summary>
    public const string RevisionAdvanced = "revision-advanced";

    /// <summary>无版本轴载体上目标状态被回读命中。</summary>
    public const string StateObserved = "state-observed";

    /// <summary>载体无版本轴，且状态回读不能成立（删除意图专用）。</summary>
    public const string RevisionUnsupported = "revision-unsupported";

    /// <summary>版本轴存在但未前进（动作未落库）。</summary>
    public const string RevisionNotAdvanced = "revision-not-advanced";

    /// <summary>删除前未见该形态、删除后出现（不得宣称版本前进；与版本轴缺失区分）。</summary>
    public const string ProbeNewCandidate = "probe-new-candidate";

    /// <summary>状态迁移后回读状态 ≠ 目标状态。</summary>
    public const string StatusNotTarget = "status-not-target";

    /// <summary>动作后目标载体消失（状态迁移不能以「消失」当完成）。</summary>
    public const string TaskDisappeared = "task-disappeared";
}

/// <summary>
/// 载体快照（完成判定的唯一输入集合）：只读结构事实，不含执行者叙述。
/// <para><see cref="RevisionComparable"/> 是显式能力声明，禁由 <c>Revision&gt;0</c> 反推。</para>
/// </summary>
public readonly record struct CarrierSnapshot(
    bool ExistsAfter,
    long RevisionBefore,
    long RevisionAfter,
    bool RevisionComparable,
    string? StatusAfter = null,
    string? TargetStatus = null,
    bool BeforeObserved = true);

/// <summary>
/// 完成判定表（唯一实现）：删除 / 状态迁移「是否成立」只在本表裁决。
/// <para>纪律：任何层（fabric / 状态提交回执 / 删除回执）不得再自写布尔组合，只能投影本表输出。</para>
/// </summary>
public static class CompletionRules
{
    /// <summary>按意图 + 载体快照裁决完成证据（全函数，封闭分支）。</summary>
    public static DeleteCompletion Judge(CompletionIntent intent, in CarrierSnapshot carrier)
    {
        // 删除前没有该形态的快照 ⇒ 「新出现候选」，与「版本轴缺失」是两种事实（禁同码）。
        if (!carrier.BeforeObserved)
            return new DeleteCompletion(DeleteCompletionKind.NotApplied, CompletionReasonCodes.ProbeNewCandidate);

        if (!carrier.ExistsAfter)
        {
            return intent == CompletionIntent.Delete
                ? new DeleteCompletion(
                    DeleteCompletionKind.AbsentAfterDelete, CompletionReasonCodes.VerifiedAbsent,
                    carrier.RevisionBefore, 0)
                : new DeleteCompletion(
                    DeleteCompletionKind.NotApplied, CompletionReasonCodes.TaskDisappeared,
                    carrier.RevisionBefore, 0);
        }

        var statusMatched = carrier.TargetStatus is not null
            && string.Equals(carrier.StatusAfter, carrier.TargetStatus, StringComparison.Ordinal);

        if (statusMatched)
        {
            // 版本前进优先记为 RevisionAdvanced；无版本轴（或幂等重放未推进）以状态回读成立。
            return carrier.RevisionComparable && carrier.RevisionAfter > carrier.RevisionBefore
                ? new DeleteCompletion(
                    DeleteCompletionKind.RevisionAdvanced, CompletionReasonCodes.RevisionAdvanced,
                    carrier.RevisionBefore, carrier.RevisionAfter)
                : new DeleteCompletion(
                    DeleteCompletionKind.StateObserved, CompletionReasonCodes.StateObserved,
                    carrier.RevisionBefore, carrier.RevisionAfter);
        }

        if (intent == CompletionIntent.StateTransition)
            return new DeleteCompletion(
                DeleteCompletionKind.NotApplied, CompletionReasonCodes.StatusNotTarget,
                carrier.RevisionBefore, carrier.RevisionAfter);

        if (!carrier.RevisionComparable)
            return new DeleteCompletion(
                DeleteCompletionKind.NotApplied, CompletionReasonCodes.RevisionUnsupported,
                carrier.RevisionBefore, carrier.RevisionAfter);

        return carrier.RevisionAfter > carrier.RevisionBefore
            ? new DeleteCompletion(
                DeleteCompletionKind.RevisionAdvanced, CompletionReasonCodes.RevisionAdvanced,
                carrier.RevisionBefore, carrier.RevisionAfter)
            : new DeleteCompletion(
                DeleteCompletionKind.NotApplied, CompletionReasonCodes.RevisionNotAdvanced,
                carrier.RevisionBefore, carrier.RevisionAfter);
    }
}