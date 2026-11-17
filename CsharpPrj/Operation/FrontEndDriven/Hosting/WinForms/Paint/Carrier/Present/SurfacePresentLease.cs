#nullable enable

using System;
using System.Threading;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 上屏租约（**唯一像素提供者**）：一次窗口上屏只允许一个持有者。
/// <para>为什么需要：窗体贴图、子控件切片、叶子 <c>BackgroundImage</c> 是三条独立 GDI 传递；
/// 任一时刻两条同时持有时，屏幕像素归属无法判定（同一区域被两个模型各画一次，
/// 失败时停在旧像素/空白且无判据）。租约把归属变成可判事实。</para>
/// <para>同线程重入不算冲突（Paint 事件在贴图过程中可能被 WM_PRINT 重入）：重入返回嵌套租约，
/// 只有**第二个持有者**（不同持有链同时持有时）才 fail-fast。</para>
/// </summary>
internal sealed class SurfacePresentLease : IDisposable
{
    private static readonly object Gate = new();
    private static SurfacePresentLease? _current;
    private static long _presentWindows;
    private static long _conflicts;

    [ThreadStatic] private static int _depth;

    private readonly string _owner;
    private readonly bool _nested;
    private int _released;

    private SurfacePresentLease(string owner, bool nested)
    {
        _owner = owner;
        _nested = nested;
    }

    /// <summary>本进程累计的窗口上屏次数（判据：每次合成帧恰 1 次 <c>PresentWindow</c>）。</summary>
    public static long PresentWindows => Interlocked.Read(ref _presentWindows);

    /// <summary>租约冲突次数（判据要求 0；非 0 ⇒ 两个像素提供者同时持有）。</summary>
    public static long Conflicts => Interlocked.Read(ref _conflicts);

    /// <summary>当前是否有持有者（诊断）。</summary>
    public static bool HasHolder
    {
        get
        {
            lock (Gate) return _current is not null;
        }
    }

    /// <summary>取得上屏权（唯一入口）。</summary>
    /// <param name="owner">持有者标识（日志/冲突证据用）。</param>
    /// <exception cref="InvalidOperationException">已有其他持有者（像素提供者冲突）。</exception>
    public static SurfacePresentLease Acquire(string owner)
    {
        if (_depth > 0)
        {
            // 同线程重入（贴图链路内的 WM_PRINT/嵌套 Paint）：不构成第二提供者。
            _depth++;
            return new SurfacePresentLease(owner, nested: true);
        }

        lock (Gate)
        {
            if (_current is not null)
            {
                Interlocked.Increment(ref _conflicts);
                throw new InvalidOperationException(
                    "present-lease-conflict: owner=" + owner + " holder=" + _current._owner);
            }

            var lease = new SurfacePresentLease(owner, nested: false);
            _current = lease;
            _depth = 1;
            return lease;
        }
    }

    /// <summary>记一次窗口上屏（唯一计数点）。</summary>
    public static void NotePresentWindow() => Interlocked.Increment(ref _presentWindows);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_nested)
        {
            _depth = Math.Max(0, _depth - 1);
            return;
        }

        if (Interlocked.Exchange(ref _released, 1) == 1) return;
        lock (Gate)
        {
            if (ReferenceEquals(_current, this)) _current = null;
            _depth = 0;
        }
    }
}
