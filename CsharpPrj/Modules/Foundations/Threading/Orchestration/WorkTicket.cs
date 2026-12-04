using System;
using Modules.Frameworks.WorkIdentity;

namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作项票据：调用前凭证（唯一可审计面）。业务只描述「做什么/在哪条车道/什么预算/能否丢弃」。
/// <para>两种预算不可混用：<see cref="FreshnessDeadline"/> 是交付判据（过期可丢），
/// <see cref="ExecutionDeadline"/> 是执行判据（到期取消执行体）。</para>
/// <para>合并键 <see cref="MergeKey"/> 是类型化工作键（作用域/用途/阶段三元组）；
/// <see cref="CoalesceKey"/> 仅为旧字符串键的迁移通道。</para>
/// <para><b>构造能力约束</b>：构造器为 internal 且不向产品程序集开放友元 ⇒ 跨程序集无法 new，
/// 产品侧只能经 <see cref="WorkTicketIssuer"/> 发券（唯一能力持有者）。测试经 Threading.Tests
/// 友元直接构造非法/边界票。属性只读，<c>default(WorkTicket) { ... }</c> 也伪造不出第二张票。</para>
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

/// <summary>
/// 发券输入（结构事实，非执行者叙述）。
/// <para>用对象初始化器表达：属性名是稳定契约，新增字段不破坏既有调用点；
/// 禁再用「13 个位置/命名实参」的构造签名（形参改名即全仓断裂）。</para>
/// </summary>
public readonly record struct WorkTicketSpec
{
    /// <summary>票面标识（trace/审计主键；身份判据仍是 <see cref="Key"/>）。</summary>
    public string Id { get; init; }

    /// <summary>用途受控词（trace 用；受控词表由调用面声明）。</summary>
    public string Purpose { get; init; }

    public ThreadLane Lane { get; init; }

    public WorkAffinity Affinity { get; init; }

    public WorkCost Cost { get; init; }

    /// <summary>旧优先级面（默认 0）；新代码不使用。</summary>
    public int Priority { get; init; }

    /// <summary>旧字符串合并键（迁移通道）；新代码必须给 <see cref="Key"/>。</summary>
    public string? CoalesceKey { get; init; }

    /// <summary>代次（只能来自 <see cref="Modules.Frameworks.WorkIdentity.WorkIdentityAuthority"/>）。</summary>
    public long Generation { get; init; }

    public TimeSpan? FreshnessDeadline { get; init; }

    public TimeSpan? ExecutionDeadline { get; init; }

    public bool AllowDrop { get; init; }

    public string? CorrelationId { get; init; }

    /// <summary>类型化工作键（车道合并/代次账主键）。</summary>
    public WorkKey? Key { get; init; }
}

/// <summary>
/// 票据发券点（内核唯一能力持有者）。跨程序集无法直接构造 <see cref="WorkTicket"/>，
/// 只能经本方法取得票据。
/// <para><b>分工</b>：本类只判「结构完整性」（Id/Purpose/代次 &gt; 0，缺失即抛，禁静默补默认值）；
/// 车道策略（UI 成本档、RequireTypedKey、执行预算与档位一致性）仍由
/// <see cref="WorkTicketAdmission"/> 单点判定，不在此重复。</para>
/// </summary>
public sealed class WorkTicketIssuer
{
    /// <summary>按规格发一张票；规格缺关键字段 ⇒ 抛（不产出半成品票据）。</summary>
    public WorkTicket Issue(in WorkTicketSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Id))
        {
            throw new ArgumentException("票据 Id 不能为空（trace/审计主键缺失 ⇒ 不可归因）", nameof(spec));
        }

        if (string.IsNullOrWhiteSpace(spec.Purpose))
        {
            throw new ArgumentException("票据 Purpose 不能为空（用途受控词缺失 ⇒ 不可审计）", nameof(spec));
        }

        if (spec.Generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), spec.Generation, "代次必须由 WorkIdentityAuthority 发号（> 0）");
        }

        return new WorkTicket(
            spec.Id,
            spec.Purpose,
            spec.Lane,
            spec.Affinity,
            spec.Cost,
            spec.Priority,
            spec.CoalesceKey,
            spec.Generation,
            spec.FreshnessDeadline,
            spec.ExecutionDeadline,
            spec.AllowDrop,
            spec.CorrelationId,
            spec.Key);
    }
}
