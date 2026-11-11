namespace Modules.Threading.Orchestration;

/// <summary>
/// 拒绝/丢弃原因码（受控词单一来源）：禁止在各调用点手写 "R-UI-COST-HIGH" 之类字符串。
/// </summary>
public enum WorkReasonCode
{
    None,
    IdMissing,
    PurposeMissing,
    UiCostHigh,
    UiBudgetExceeded,
    AffinityMismatch,
    CoalesceNotDroppable,
    DeadlineMissing,
    GenerationRegression,
    Duplicate,
    QueueFull,
    QueueEvicted,
    LaneStopped,
    RuntimeDisposed
}

/// <summary>原因码 → 稳定文本（日志/门禁比对用；文本一经发布不得改名）。</summary>
public static class WorkReasonCodeExtensions
{
    public static string ToCode(this WorkReasonCode code) => code switch
    {
        WorkReasonCode.None => "R-NONE",
        WorkReasonCode.IdMissing => "R-ID-MISSING",
        WorkReasonCode.PurposeMissing => "R-PURPOSE-MISSING",
        WorkReasonCode.UiCostHigh => "R-UI-COST-HIGH",
        WorkReasonCode.UiBudgetExceeded => "R-UI-BUDGET-EXCEEDED",
        WorkReasonCode.AffinityMismatch => "R-AFFINITY-MISMATCH",
        WorkReasonCode.CoalesceNotDroppable => "R-COALESCE-NOT-DROPPABLE",
        WorkReasonCode.DeadlineMissing => "R-DEADLINE-MISSING",
        WorkReasonCode.GenerationRegression => "R-GENERATION-REGRESSION",
        WorkReasonCode.Duplicate => "R-DUPLICATE",
        WorkReasonCode.QueueFull => "R-QUEUE-FULL",
        WorkReasonCode.QueueEvicted => "R-QUEUE-EVICTED",
        WorkReasonCode.LaneStopped => "R-LANE-STOPPED",
        WorkReasonCode.RuntimeDisposed => "R-RUNTIME-DISPOSED",
        _ => "R-UNKNOWN"
    };
}
