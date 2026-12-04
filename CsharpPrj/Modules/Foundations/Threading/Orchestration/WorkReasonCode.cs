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

    /// <summary>必交档（<see cref="WorkCost.MustDeliver"/>）声明了执行截止：自相矛盾（截止的唯一用途是超界取消）。</summary>
    DeadlineForbidden,

    GenerationRegression,
    Duplicate,
    QueueFull,
    QueueEvicted,
    LaneStopped,
    RuntimeDisposed,

    /// <summary>车道要求有效的领域类型键，票据无键、只有 Legacy 键或键结构残缺：拒绝执行（L2 准入）。</summary>
    KeyClassMissing,

    /// <summary>提交者解析不到可用车道（运行时未装配/已释放/车道为 inline）：调用方须走就地回退。</summary>
    LaneUnavailable,

    /// <summary>
    /// 调用方作用域未解析（由宿主渲染桥显式归因，不由车道/准入产生）。
    /// <para>用于「空 scope 不再静默全量」的可审计原因码；文本一经发布不得改名。</para>
    /// </summary>
    ScopeUnresolved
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
        WorkReasonCode.DeadlineForbidden => "R-DEADLINE-FORBIDDEN",
        WorkReasonCode.GenerationRegression => "R-GENERATION-REGRESSION",
        WorkReasonCode.Duplicate => "R-DUPLICATE",
        WorkReasonCode.QueueFull => "R-QUEUE-FULL",
        WorkReasonCode.QueueEvicted => "R-QUEUE-EVICTED",
        WorkReasonCode.LaneStopped => "R-LANE-STOPPED",
        WorkReasonCode.RuntimeDisposed => "R-RUNTIME-DISPOSED",
        WorkReasonCode.KeyClassMissing => "R-KEY-CLASS-MISSING",
        WorkReasonCode.LaneUnavailable => "R-LANE-UNAVAILABLE",
        WorkReasonCode.ScopeUnresolved => "R-SCOPE-UNRESOLVED",
        _ => "R-UNKNOWN"
    };
}
