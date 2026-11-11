namespace Modules.Threading.Orchestration;

/// <summary>
/// 单车道观测快照（计数可复算；<see cref="UiOverBudget"/> 必须为 0 或可解释）。
/// </summary>
public readonly record struct LaneSnapshot(
    string Lane,
    int Queued,
    int Running,
    long Completed,
    long Superseded,
    long Dropped,
    long Rejected,
    double MaxQueueMs,
    double P95RunMs,
    int UiOverBudget,
    string? LastError,
    DateTimeOffset? LastErrorAt)
{
    public static LaneSnapshot Empty(ThreadLane lane)
        => new(lane.ToString(), 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null);
}
