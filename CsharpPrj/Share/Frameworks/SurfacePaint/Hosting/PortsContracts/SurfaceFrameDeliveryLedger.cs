#nullable enable

using System.Threading;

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
/// 交付单账本（M4）：**唯一累加点**，恒等式
/// <c>Composed == Delivered + Partial + Superseded + Aborted + Pending</c>（Pending = 已开始未记账）。
/// <para>其它出口（耗时/健康/日志）只读本账快照，禁各记一套。</para>
/// </summary>
public static class SurfaceFrameDeliveryLedger
{
    private static long _composed;
    private static long _delivered;
    private static long _partial;
    private static long _superseded;
    private static long _aborted;
    private static long _pending;

    /// <summary>开始一次合成尝试（Composed+1、Pending+1）。</summary>
    public static void Begin()
    {
        Interlocked.Increment(ref _composed);
        Interlocked.Increment(ref _pending);
    }

    /// <summary>尝试收口（Pending-1，对应档 +1）。同一尝试只允许调用一次。</summary>
    /// <param name="kind">交付档。</param>
    public static void Record(SurfaceFrameDeliveryKind kind)
    {
        Interlocked.Decrement(ref _pending);
        switch (kind)
        {
            case SurfaceFrameDeliveryKind.Delivered:
                Interlocked.Increment(ref _delivered);
                break;
            case SurfaceFrameDeliveryKind.Partial:
                Interlocked.Increment(ref _partial);
                break;
            case SurfaceFrameDeliveryKind.Superseded:
                Interlocked.Increment(ref _superseded);
                break;
            default:
                Interlocked.Increment(ref _aborted);
                break;
        }
    }

    /// <summary>进入合成尝试次数。</summary>
    public static long Composed => Interlocked.Read(ref _composed);

    /// <summary>整帧交付次数。</summary>
    public static long Delivered => Interlocked.Read(ref _delivered);

    /// <summary>部分交付次数。</summary>
    public static long Partial => Interlocked.Read(ref _partial);

    /// <summary>被取代次数。</summary>
    public static long Superseded => Interlocked.Read(ref _superseded);

    /// <summary>设备级中止次数。</summary>
    public static long Aborted => Interlocked.Read(ref _aborted);

    /// <summary>已开始未记账次数（恒等式闭合项）。</summary>
    public static long Pending => Interlocked.Read(ref _pending);

    /// <summary>恒等式是否成立（逐周期可复算）。</summary>
    public static bool IdentityHolds => Composed == Delivered + Partial + Superseded + Aborted + Pending;

    /// <summary>只读快照（日志/断言用）。</summary>
    public static SurfaceFrameDeliveryFacts Snapshot()
        => new(Composed, Delivered, Partial, Superseded, Aborted, Pending);
}

/// <summary>交付账快照。</summary>
/// <param name="Composed">进入尝试次数。</param>
/// <param name="Delivered">整帧交付。</param>
/// <param name="Partial">部分交付。</param>
/// <param name="Superseded">被取代。</param>
/// <param name="Aborted">设备级中止。</param>
/// <param name="Pending">已开始未记账。</param>
public sealed record SurfaceFrameDeliveryFacts(
    long Composed, long Delivered, long Partial, long Superseded, long Aborted, long Pending);
