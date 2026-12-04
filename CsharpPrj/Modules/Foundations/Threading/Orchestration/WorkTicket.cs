using Modules.Frameworks.WorkIdentity;

namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作项票据：调用前凭证（唯一可审计面）。业务只描述「做什么/在哪条车道/什么预算/能否丢弃」。
/// <para>两种预算不可混用：<see cref="FreshnessDeadline"/> 是交付判据（过期可丢），
/// <see cref="ExecutionDeadline"/> 是执行判据（到期取消执行体）。</para>
/// <para>合并键 <see cref="MergeKey"/> 是类型化工作键（作用域/用途/阶段三元组）；
/// <see cref="CoalesceKey"/> 仅为旧字符串键的迁移通道。</para>
/// <para><b>构造能力约束</b>：构造器为 internal，属性只读。外部消费者既不能 new，
/// 也不能用 <c>default(WorkTicket) { ... }</c> 伪造第二张票；只有受信提交面与测试友元程序集可以发券。</para>
/// </summary>
public readonly struct WorkTicket
{
    internal WorkTicket(
        string id,
        string purpose,
        ThreadLane lane,
        WorkAffinity affinity,
        WorkCost cost,
        int priority = 0,
        string? coalesceKey = null,
        long generation = 0,
        TimeSpan? freshnessDeadline = null,
        TimeSpan? executionDeadline = null,
        bool allowDrop = false,
        string? correlationId = null,
        WorkKey? key = null)
    {
        Id = id;
        Purpose = purpose;
        Lane = lane;
        Affinity = affinity;
        Cost = cost;
        Priority = priority;
        CoalesceKey = coalesceKey;
        Generation = generation;
        FreshnessDeadline = freshnessDeadline;
        ExecutionDeadline = executionDeadline;
        AllowDrop = allowDrop;
        CorrelationId = correlationId;
        Key = key;
    }

    public string Id { get; }
    public string Purpose { get; }
    public ThreadLane Lane { get; }
    public WorkAffinity Affinity { get; }
    public WorkCost Cost { get; }
    public int Priority { get; }
    public string? CoalesceKey { get; }
    public long Generation { get; }
    public TimeSpan? FreshnessDeadline { get; }
    public TimeSpan? ExecutionDeadline { get; }
    public bool AllowDrop { get; }
    public string? CorrelationId { get; }
    public WorkKey? Key { get; }

    /// <summary>
    /// 车道合并/代次账的有效键：类型化键优先；旧字符串键显式降级为 <see cref="WorkKey.Legacy"/>。
    /// <para>空/空白键 ⇒ null（不参与合并/代次账）；空白不再是「一个合法命名空间」。</para>
    /// </summary>
    public WorkKey? MergeKey
        => Key ?? (string.IsNullOrWhiteSpace(CoalesceKey) ? null : WorkKey.Legacy(CoalesceKey));
}
