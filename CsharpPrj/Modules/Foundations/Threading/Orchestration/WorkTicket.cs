using Modules.Frameworks.WorkIdentity;

namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作项票据：调用前凭证（唯一可审计面）。业务只描述「做什么/在哪条车道/什么预算/能否丢弃」。
/// <para>两种预算不可混用：<see cref="FreshnessDeadline"/> 是交付判据（过期可丢），
/// <see cref="ExecutionDeadline"/> 是执行判据（到期取消执行体）。</para>
/// <para>合并键 <see cref="Key"/> 是类型化工作键（作用域/用途/阶段三元组）；
/// <see cref="CoalesceKey"/> 仅为旧字符串键的迁移通道（一版后删除）。</para>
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
    string? CorrelationId = null,
    WorkKey? Key = null)
{
    /// <summary>
    /// 车道合并/代次账的有效键：类型化键优先；旧字符串键显式降级为 <see cref="WorkKey.Legacy"/>。
    /// <para>空/空白键 ⇒ null（不参与合并/代次账）；空白不再是「一个合法命名空间」。</para>
    /// </summary>
    public WorkKey? MergeKey
        => Key ?? (string.IsNullOrWhiteSpace(CoalesceKey) ? null : WorkKey.Legacy(CoalesceKey));

    /// <summary>派生一张同票据的新代际（同键代际必须单调递增，INV-10）。</summary>
    public WorkTicket WithGeneration(long generation) => this with { Generation = generation };
}
