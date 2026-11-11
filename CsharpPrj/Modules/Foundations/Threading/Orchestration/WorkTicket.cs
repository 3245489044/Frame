namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作项票据：调用前凭证（唯一可审计面）。业务只描述「做什么/在哪条车道/什么预算/能否丢弃」。
/// <para>两种预算不可混用：<see cref="FreshnessDeadline"/> 是交付判据（过期可丢），
/// <see cref="ExecutionDeadline"/> 是执行判据（到期取消执行体）。</para>
/// </summary>
public readonly record struct WorkTicket(
    string Id,
    string Purpose,
    ThreadLane Lane,
    WorkAffinity Affinity,
    WorkCost Cost,
    int Priority = 0,
    string? CoalesceKey = null,
    long Generation = 0,
    TimeSpan? FreshnessDeadline = null,
    TimeSpan? ExecutionDeadline = null,
    bool AllowDrop = false,
    string? CorrelationId = null)
{
    /// <summary>派生一张同票据的新代际（同键代际必须单调递增，INV-10）。</summary>
    public WorkTicket WithGeneration(long generation) => this with { Generation = generation };
}
