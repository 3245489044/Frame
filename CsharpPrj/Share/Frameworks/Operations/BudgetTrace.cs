using Modules.Threading;

namespace Share.Frameworks.Operations;

/// <summary>
/// 操作预算快照（可复算）：回答「谁申请、剩多少、谁先到」。
/// <para>唯一 deadline 根由 <see cref="OperationBudget"/> 持有；本类型只是只读投影，不参与判定。</para>
/// </summary>
public sealed record BudgetTrace(
    string RootOwner,
    TimeSpan DeclaredTotal,
    TimeSpan Remaining,
    bool HasDeadline,
    bool Expired,
    string? Stage,
    int ChildCount,
    string Origin)
{
    public bool IsUnbounded => !HasDeadline;
}
