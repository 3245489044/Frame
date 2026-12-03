#nullable enable

using System.Threading;
using Modules.Frameworks.DeliveryChain;

namespace Share.SurfacePaint.Hosting;

/// <summary>交付档（M4）：每次合成尝试恰落入一档。</summary>
public enum SurfaceFrameDeliveryKind
{
    /// <summary>整帧交付。</summary>
    Delivered,

    /// <summary>部分交付（有卡失败但仍有成品）。</summary>
    Partial,

    /// <summary>被更新代次取代（未上屏）。</summary>
    Superseded,

    /// <summary>设备/宿主级失败（无成品）。</summary>
    Aborted,
}

/// <summary>
/// 交付单账本（M4）：**唯一账本 = K2 交付链**；恒等式
/// <c>Composed == Delivered + Partial + Superseded + Aborted + Pending</c> 由内核计数投影。
/// <para>每个尝试使用独立主体（<c>surface.frame#序列</c>），避免「新尝试取代旧在途」把
/// 独立尝试误算成取代；进程聚合读数走 <see cref="IDeliveryChain.SnapshotAll"/>。</para>
/// <para>其它出口（耗时/健康/日志）只读本账快照，禁各记一套。</para>
/// </summary>
public static class SurfaceFrameDeliveryLedger
{
    private const string SubjectPrefix = "surface.frame#";

    // 实例持有账本（仅容器是静态 readonly，状态在实例内 ⇒ 满足 CF-W-09）。
    private static readonly DeliveryChain Chain = new();

    /// <summary>开始一次合成尝试（返回交付令牌；Composed+1、Pending+1）。</summary>
    public static DeliveryToken Begin()
    {
        // 独立主体（每次尝试一个）：避免「新尝试取代旧在途」把独立尝试误算成取代。
        var subject = SubjectPrefix + Guid.NewGuid().ToString("N");
        return Chain.Submit(subject, 1);
    }

    /// <summary>尝试收口（Pending-1，对应档 +1）。同一尝试只允许调用一次。</summary>
    /// <param name="token">开始尝试时返回的令牌。</param>
    /// <param name="kind">交付档。</param>
    public static void Record(in DeliveryToken token, SurfaceFrameDeliveryKind kind)
    {
        switch (kind)
        {
            case SurfaceFrameDeliveryKind.Delivered:
                Chain.Publish(token);
                Chain.Apply(token, "delivered");
                break;
            case SurfaceFrameDeliveryKind.Partial:
                Chain.Publish(token);
                Chain.Apply(token, "partial");
                break;
            case SurfaceFrameDeliveryKind.Superseded:
                Chain.Supersede(token, "superseded");
                break;
            default:
                Chain.Abandon(token, "aborted");
                break;
        }
    }

    /// <summary>进入合成尝试次数（内核累计提交数）。</summary>
    public static long Composed => Chain.SnapshotAll().Submitted;

    /// <summary>整帧交付次数。</summary>
    public static long Delivered => Chain.SnapshotAll().AppliedBy("delivered");

    /// <summary>部分交付次数。</summary>
    public static long Partial => Chain.SnapshotAll().AppliedBy("partial");

    /// <summary>被取代次数。</summary>
    public static long Superseded => Chain.SnapshotAll().Superseded;

    /// <summary>设备级中止次数。</summary>
    public static long Aborted => Chain.SnapshotAll().Abandoned;

    /// <summary>已开始未记账次数（在途：已提交未发布 + 已发布未落屏）。</summary>
    public static long Pending => Chain.SnapshotAll().Live;

    /// <summary>恒等式是否成立（内核单点判定，本类不做第二份对账）。</summary>
    public static bool IdentityHolds => Chain.SnapshotAll().IdentityHolds;

    /// <summary>只读快照（日志/断言用）。</summary>
    public static SurfaceFrameDeliveryFacts Snapshot()
    {
        var counts = Chain.SnapshotAll();
        return new SurfaceFrameDeliveryFacts(
            counts.Submitted,
            counts.AppliedBy("delivered"),
            counts.AppliedBy("partial"),
            counts.Superseded,
            counts.Abandoned,
            counts.Live,
            counts.IdentityHolds);
    }
}

/// <summary>交付账快照（K2 计数投影；<see cref="IdentityHolds"/> 由内核给出）。</summary>
/// <param name="Composed">进入尝试次数。</param>
/// <param name="Delivered">整帧交付。</param>
/// <param name="Partial">部分交付。</param>
/// <param name="Superseded">被取代。</param>
/// <param name="Aborted">设备级中止。</param>
/// <param name="Pending">已开始未记账。</param>
/// <param name="KernelIdentityHolds">内核恒等式判定（唯一实现来源）。</param>
public sealed record SurfaceFrameDeliveryFacts(
    long Composed, long Delivered, long Partial, long Superseded, long Aborted, long Pending,
    bool KernelIdentityHolds)
{
    /// <summary>恒等式是否成立（转发内核判定，不重算）。</summary>
    public bool IdentityHolds => KernelIdentityHolds;
}

