namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作结果分类（拒绝/丢弃同样计入观测，不静默）：
/// <c>Rejected</c> 未入队、<c>Dropped</c> 入队后被挤掉、<c>Superseded</c> 被更新代际取代。
/// </summary>
public enum WorkOutcome
{
    Completed,
    Superseded,
    Dropped,
    Rejected,
    Cancelled,
    TimedOut,
    Faulted
}
