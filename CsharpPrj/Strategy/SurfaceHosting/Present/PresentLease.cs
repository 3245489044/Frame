#nullable enable

using System;
using System.Threading;
using Modules.Frameworks.Ownership;

namespace Strategy.SurfaceHosting.Present;

/// <summary>
/// 上屏租约（**唯一像素提供者**）：一次窗口上屏只允许一个持有者。
/// <para>K3 适配器：单写者仲裁由所有权内核完成，本类只做「进程级上屏资源 + 线程重入标识」投影。</para>
/// <para>为什么需要：窗体贴图、子控件切片、叶子 <c>BackgroundImage</c> 是三条独立 GDI 传递；
/// 任一时刻两条同时持有时，屏幕像素归属无法判定（同一区域被两个模型各画一次，
/// 失败时停在旧像素/空白且无判据）。租约把归属变成可判事实。</para>
/// <para>同线程重入不算冲突（Paint 事件在贴图过程中可能被 WM_PRINT 重入）：持有者标识带线程号，
/// 内核按持有者重入返回嵌套租约；只有**第二个持有者**才 fail-fast。</para>
/// </summary>
public sealed class PresentLease : IDisposable
{
    // 实例持有账本（仅容器是静态 readonly，状态在实例内 ⇒ 满足 CF-W-09）。
    private static readonly ResourceOwnership Ownership = new();
    private static readonly ResourceId Resource = new("surface.present", "process");
    private static long _presentWindows;

    private readonly ResourceLease _lease;
    private int _released;

    private PresentLease(ResourceLease lease) => _lease = lease;

    /// <summary>本进程累计的窗口上屏次数（判据：每次合成帧恰 1 次 <c>PresentWindow</c>）。</summary>
    public static long PresentWindows => Interlocked.Read(ref _presentWindows);

    /// <summary>租约冲突次数（判据要求 0；非 0 ⇒ 两个像素提供者同时持有）。</summary>
    public static long Conflicts => Ownership.Conflicts;

    /// <summary>当前是否有持有者（诊断）。</summary>
    public static bool HasHolder => Ownership.IsHeld(Resource);

    /// <summary>取得上屏权（唯一入口）。</summary>
    /// <param name="owner">持有者标识（日志/冲突证据用）。</param>
    /// <exception cref="InvalidOperationException">已有其他持有者（像素提供者冲突）。</exception>
    public static PresentLease Acquire(string owner)
    {
        if (string.IsNullOrWhiteSpace(owner))
        {
            throw new ArgumentException("上屏租约持有者不能为空", nameof(owner));
        }

        // 线程号进入持有者标识：保持既有「同线程重入 = 嵌套」语义（内核按持有者判定重入）。
        var holder = owner + "#" + Environment.CurrentManagedThreadId;
        try
        {
            return new PresentLease(Ownership.Acquire(Resource, ResourceUse.Write, holder));
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException("present-lease-conflict: " + ex.Message, ex);
        }
    }

    /// <summary>记一次窗口上屏（唯一计数点）。</summary>
    public static void NotePresentWindow() => Interlocked.Increment(ref _presentWindows);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 1) return;
        _lease.Dispose();
    }
}

