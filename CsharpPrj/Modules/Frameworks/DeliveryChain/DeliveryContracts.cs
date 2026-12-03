#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.DeliveryChain;

/// <summary>交付状态（令牌驱动；终态 = Applied / Superseded / Abandoned）。</summary>
public enum DeliveryState
{
    /// <summary>已创建但尚未提交（保留态，正常路径不出现）。</summary>
    Pending,

    /// <summary>已提交，尚未发布。</summary>
    Submitted,

    /// <summary>已发布，尚未落屏（可落屏的唯一前置）。</summary>
    Published,

    /// <summary>已落屏（终态）。</summary>
    Applied,

    /// <summary>被更新代次取代（终态）。</summary>
    Superseded,

    /// <summary>明确放弃（终态；窗口摘除等）。</summary>
    Abandoned,
}

/// <summary>交付令牌（只能由 <see cref="IDeliveryChain.Submit"/> 返回；调用方不得手写代次）。</summary>
/// <param name="Id">令牌唯一标识。</param>
/// <param name="Subject">交付主体（域侧不透明标识，如窗口标识）。</param>
/// <param name="Generation">提交代次（单调；由调用方按内核租约给出）。</param>
/// <param name="State">令牌创建时状态（仅提示；权威状态以链内账本为准）。</param>
public readonly record struct DeliveryToken(Guid Id, string Subject, long Generation, DeliveryState State);

/// <summary>
/// 交付计数快照（唯一恒等式载体）。
/// <para>恒等式：<c>Submitted == Applied + Superseded + Abandoned + Pending + PublishedLive</c>；
/// <c>Pending</c> = 已提交未发布（在途），<c>PublishedLive</c> = 已发布未落屏（在途）。</para>
/// </summary>
/// <param name="Submitted">累计提交数（分母）。</param>
/// <param name="Published">累计发布次数（历史，供 ApplyMatchesPublish）。</param>
/// <param name="Applied">累计落屏数（终态成功）。</param>
/// <param name="Superseded">累计被取代数（终态）。</param>
/// <param name="Abandoned">累计放弃数（终态）。</param>
/// <param name="Pending">已提交未发布（在途）。</param>
/// <param name="PublishedLive">已发布未落屏（在途）。</param>
/// <param name="AppliedByCause">按原因码分档的落屏数（域侧四档投影的唯一来源）。</param>
public readonly record struct DeliveryCounts(
    long Submitted,
    long Published,
    long Applied,
    long Superseded,
    long Abandoned,
    long Pending,
    long PublishedLive,
    IReadOnlyDictionary<string, long> AppliedByCause)
{
    /// <summary>无账。</summary>
    public static readonly DeliveryCounts Empty =
        new(0, 0, 0, 0, 0, 0, 0, new Dictionary<string, long>(StringComparer.Ordinal));

    /// <summary>在途令牌数（已提交未落屏、未被取代/放弃）。</summary>
    public long Live => Pending + PublishedLive;

    /// <summary>交付恒等式是否成立（逐周期可复算）。</summary>
    public bool IdentityHolds => Submitted == Applied + Superseded + Abandoned + Live;

    /// <summary>落屏不得超过发布（状态机保证）。</summary>
    public bool ApplyMatchesPublish => Applied <= Published;

    /// <summary>按原因码取落屏数（无记录 ⇒ 0）。</summary>
    /// <param name="cause">原因码。</param>
    public long AppliedBy(string cause)
        => AppliedByCause.TryGetValue(cause, out var value) ? value : 0;
}

/// <summary>交付链（交付类事实的唯一账本）。</summary>
public interface IDeliveryChain
{
    /// <summary>
    /// 提交一次交付：同主体的更早非终态令牌被隐式取代（Superseded），返回新令牌（状态 = Submitted）。
    /// </summary>
    /// <param name="subject">交付主体。</param>
    /// <param name="generation">提交代次。</param>
    DeliveryToken Submit(string subject, long generation);

    /// <summary>发布（只接受 Submitted）。</summary>
    /// <param name="token">提交返回的令牌。</param>
    bool Publish(in DeliveryToken token);

    /// <summary>落屏（只接受 Published）；<paramref name="cause"/> 为受控原因码（如 delivered/partial）。</summary>
    /// <param name="token">已发布令牌。</param>
    /// <param name="cause">受控原因码。</param>
    bool Apply(in DeliveryToken token, string cause);

    /// <summary>明确放弃（只接受非终态）。</summary>
    /// <param name="token">非终态令牌。</param>
    /// <param name="cause">受控原因码。</param>
    bool Abandon(in DeliveryToken token, string cause);

    /// <summary>明确取代（只接受非终态）。</summary>
    /// <param name="token">非终态令牌。</param>
    /// <param name="cause">受控原因码。</param>
    bool Supersede(in DeliveryToken token, string cause);

    /// <summary>按代次取代同主体全部更早的在途令牌（返回被取代数）。</summary>
    /// <param name="subject">交付主体。</param>
    /// <param name="olderThanGeneration">新代次（严格大于该值的在途令牌不受影响）。</param>
    /// <param name="cause">受控原因码。</param>
    int SupersedeOlder(string subject, long olderThanGeneration, string cause);

    /// <summary>放弃同主体全部在途令牌（窗口摘除等终态；返回被放弃数）。</summary>
    /// <param name="subject">交付主体。</param>
    /// <param name="cause">受控原因码。</param>
    int AbandonLive(string subject, string cause);

    /// <summary>某主体的计数快照。</summary>
    /// <param name="subject">交付主体。</param>
    DeliveryCounts Snapshot(string subject);

    /// <summary>全部主体的聚合计数快照（进程账用）。</summary>
    DeliveryCounts SnapshotAll();

    /// <summary>非法转换被拒次数（可观测出口；不静默）。</summary>
    long Refusals { get; }
}
