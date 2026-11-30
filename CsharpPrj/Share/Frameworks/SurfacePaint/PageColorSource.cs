using System.Threading;
using Share.SurfacePaint.Hosting;

namespace Share.SurfacePaint;

/// <summary>
/// 页色端口（进程级·**单一写入点**）：声明页底色与窗口级 body 姿态的唯一读取面。
/// <para>为什么需要端口：同帧页底有四个写点（窗体页底、叶子兜底、合成基、控制器背景），
/// 各自读计划/目录/CSS 会产出两套底色；端口把「值」收成一份，写者只有外观装配器。</para>
/// <para>与 <see cref="Materials.SurfaceMaterialCatalog"/> 同层：消费者（Frame 宿主 / FileDriven 日志）
/// 只需本程序集，不再新增跨子树引用。</para>
/// </summary>
public static class PageColorSource
{
    private static readonly object Gate = new();
    private static uint? _argb;
    private static bool _transparent;
    private static long _revision;

    /// <summary>声明页底色（0xAARRGGBB；null = 未声明/未装配，禁伪造）。</summary>
    public static uint? Current
    {
        get
        {
            lock (Gate)
            {
                return _argb;
            }
        }
    }

    /// <summary>窗口级 body 姿态：true = 显式透明（玻璃窗口）。</summary>
    public static bool BodyTransparent
    {
        get
        {
            lock (Gate)
            {
                return _transparent;
            }
        }
    }

    /// <summary>发布代次（任一发布/清空单调递增；缓存键用）。</summary>
    public static long Revision => Interlocked.Read(ref _revision);

    /// <summary>
    /// 发布一次（**唯一写者 = 外观装配器**）：页色与姿态必须成对给出，禁两步写入。
    /// </summary>
    /// <param name="argb">声明页底色（null = 未声明）。</param>
    /// <param name="bodyTransparent">窗口级 body 是否显式透明。</param>
    public static void Publish(uint? argb, bool bodyTransparent)
    {
        lock (Gate)
        {
            _argb = argb;
            _transparent = bodyTransparent;
        }

        Interlocked.Increment(ref _revision);
    }

    /// <summary>清空（卸载外观；读方回到「未装配」显式分支，禁保留上一档底色）。</summary>
    public static void Clear() => Publish(null, false);

    /// <summary>
    /// 页底色的**唯一读取出口**：窗口级端口优先，未建窗口态回落进程端口。
    /// <para>消费方（合成基/叶子兜底/主题绑定）一律调本方法，不得再各自写
    /// <c>window?.Current ?? PageColorSource.Current</c>——同一回退在多个调用点各写一份，
    /// 换肤拍内会取到不同代的页色（审计 X3）。</para>
    /// </summary>
    public static uint? Resolve(IPageColorSource? window) => window?.Current ?? Current;

    /// <summary>窗口级 body 姿态的唯一读取出口（回退规则同 <see cref="Resolve"/>）。</summary>
    public static bool ResolveBodyTransparent(IPageColorSource? window)
        => window?.BodyTransparent ?? BodyTransparent;
}
