namespace Modules.Threading.Orchestration;

/// <summary>
/// 单车道观测快照（计数可复算；<see cref="UiOverBudget"/> 必须为 0 或可解释）。
/// <para><see cref="Cancelled"/> 单列：取消是外部意图（车道停止 / 调用方取消），不是失败，
/// 因此不计入 <see cref="Rejected"/>，也不写 <see cref="LastError"/>；但必须留账（禁静默）。</para>
/// </summary>
public readonly record struct LaneSnapshot(
    string Lane,
    int Queued,
    int Running,
    long Completed,
    long Superseded,
    long Dropped,
    long Rejected,
    long Cancelled,
    double MaxQueueMs,
    double P95RunMs,
    int UiOverBudget,
    string? LastError,
    DateTimeOffset? LastErrorAt)
{
    public static LaneSnapshot Empty(ThreadLane lane)
        => new(lane.ToString(), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null);
}
