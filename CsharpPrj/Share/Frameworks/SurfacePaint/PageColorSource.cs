using Modules.Frameworks.SurfaceEffectivePlan;
using Share.SurfacePaint.Hosting;

namespace Share.SurfacePaint;

/// <summary>一次读取的页底状态；颜色、透明姿态和代次不可来自不同发布。</summary>
public sealed record PageColorSnapshot(uint? Argb, bool BodyTransparent, long Revision);

/// <summary>
/// 进程级页色基线（单一写入点 = 外观装配器）。窗口覆盖由 <c>IPageColorSource</c> 提供；
/// 需要窗口回退的消费者统一调用 <see cref="ResolveSnapshot"/>，一次取得完整快照。
/// </summary>
public static class PageColorSource
{
    private static readonly AtomicSnapshot<PageColorSnapshot> State = new(new PageColorSnapshot(null, false, 0));
    private static readonly object PublishGate = new();

    /// <summary>声明页底色（0xAARRGGBB；null = 未声明/未装配）。</summary>
    public static uint? Current => Snapshot.Argb;

    /// <summary>窗口级 body 姿态：true = 显式透明（玻璃窗口）。</summary>
    public static bool BodyTransparent => Snapshot.BodyTransparent;

    /// <summary>发布代次；与 <see cref="Snapshot"/> 来自同一原子信封。</summary>
    public static long Revision => Snapshot.Revision;

    /// <summary>进程基线的一次完整读取。</summary>
    public static PageColorSnapshot Snapshot => State.Current!.Value;

    /// <summary>发布一次：页色与姿态必须成对给出。</summary>
    public static void Publish(uint? argb, bool bodyTransparent)
    {
        lock (PublishGate)
        {
            var previous = Snapshot;
            State.Publish(new PageColorSnapshot(argb, bodyTransparent, previous.Revision + 1));
        }
    }

    /// <summary>清空（卸载外观；读方回到未装配分支）。</summary>
    public static void Clear() => Publish(null, false);

    /// <summary>只解析页色的兼容出口；需要透明姿态时必须调用 <see cref="ResolveSnapshot"/>。</summary>
    public static uint? Resolve(IPageColorSource? window) => ResolveSnapshot(window).Argb;

    /// <summary>
    /// 页底唯一解析出口：窗口源通过 <see cref="IPageColorSource.Snapshot"/> 一次给出覆盖或继承结果；
    /// 无窗口源时读取同一份进程基线。禁止调用方分别读取 Current/BodyTransparent/Revision。
    /// </summary>
    public static PageColorSnapshot ResolveSnapshot(IPageColorSource? window)
        => window?.Snapshot ?? Snapshot;
}
