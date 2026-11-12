#nullable enable

using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FrontEndDriven.Shared.Utils;

/// <summary>
/// UI 线程封送核心（单一权威实现）：BeginInvoke + TaskCompletionSource + 超时，防自锁（EL-4 语义）。
/// 消除 WinFormsUIDispatcher.Send 与 UiThreadHelper.DispatchIfNeeded 的同构重复与缺陷漂移
/// （两处曾各自复制"BeginInvoke + TCS + 5s 超时 + 异常回传"，修复只落一处漂移）。
/// 语义：目标为空/已在线程（InvokeRequired=false）→ 直接执行；跨线程 → 封送。
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class UiDispatcherCore
{
    /// <summary>
    /// 封送「无响应」告警阈值（毫秒）：<b>只记一次告警，不截断等待</b>。
    /// <para>原实现把它当硬超时，超时即抛 <see cref="TimeoutException"/> 并丢弃结果。2026-11-11 启动日志实测
    /// `UiStallProbe_stall` 单次连续阻塞 8141ms / 8340ms（8 次合计 25151ms）——超过该阈值 ⇒
    /// 「5000ms 超时」这个判据在真实阻塞面前只会产生假失败，抓不到阻塞本身，属「判据不可失败」。
    /// </para>
    /// <para>现语义：到点只告警（<c>UiDispatcher_dispatch_slow</c>），继续等待真实完成；
    /// 真正的失败上界交给宿主生命周期（目标控件 <see cref="Control.Disposed"/> ⇒
    /// <see cref="ObjectDisposedException"/>），不再用墙钟上限猜测 UI 活性。</para>
    /// </summary>
    public const int SyncDispatchWarnAfterMs = 5000;

    /// <summary>
    /// 在目标控件所属 UI 线程同步执行委托并返回结果（任一线程）。
    /// 已在线程/无目标 → 直接执行；否则 BeginInvoke + TCS。
    /// 超过 <see cref="SyncDispatchWarnAfterMs"/> 只告警一次并继续等待；目标释放 ⇒ <see cref="ObjectDisposedException"/>；
    /// 委托异常原样回抛。
    /// </summary>
    public static TResult DispatchIfNeeded<TResult>(Control? target, Func<TResult> func)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));

        if (target == null || !target.InvokeRequired)
            return func();

        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler onDisposed = (_, _) => tcs.TrySetException(HostClosed(target));
        target.Disposed += onDisposed;
        try
        {
            target.BeginInvoke(new Action(() =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }));

            var handle = ((IAsyncResult)tcs.Task).AsyncWaitHandle;
            while (!handle.WaitOne(SyncDispatchWarnAfterMs))
                WarnSlowDispatch(target, sync: true);

            return tcs.Task.GetAwaiter().GetResult();
        }
        finally
        {
            target.Disposed -= onDisposed;
        }
    }

    /// <summary>
    /// 同步封送并带上界：超过 <paramref name="giveUpAfterMs"/> 仍未完成则以 <see cref="TimeoutException"/> 失败，
    /// 调用线程不再无限挂住。
    /// <para>与无上界重载并存、语义独立：到 <see cref="SyncDispatchWarnAfterMs"/> 仍只告警，
    /// 到 <paramref name="giveUpAfterMs"/> 才放弃等待。放弃后委托可能仍在 UI 队列里，
    /// 其结果被丢弃（<c>TrySet*</c> 不会与后到的结果冲突）。
    /// <paramref name="giveUpAfterMs"/> &lt;= 0 视为「无上界」，等价于无参重载。</para>
    /// </summary>
    public static TResult DispatchIfNeeded<TResult>(Control? target, Func<TResult> func, int giveUpAfterMs)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));
        if (giveUpAfterMs <= 0) return DispatchIfNeeded(target, func);

        if (target == null || !target.InvokeRequired)
            return func();

        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler onDisposed = (_, _) => tcs.TrySetException(HostClosed(target));
        target.Disposed += onDisposed;
        try
        {
            target.BeginInvoke(new Action(() =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }));

            var handle = ((IAsyncResult)tcs.Task).AsyncWaitHandle;
            var deadline = Environment.TickCount64 + giveUpAfterMs;
            while (true)
            {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    tcs.TrySetException(new TimeoutException(
                        $"UI 封送超过 {giveUpAfterMs}ms 未完成（{target.GetType().Name}）：放弃等待，不挂住调用线程。"));
                    break;
                }

                if (handle.WaitOne((int)Math.Min(remaining, SyncDispatchWarnAfterMs)))
                    break;

                WarnSlowDispatch(target, sync: true);
            }

            return tcs.Task.GetAwaiter().GetResult();
        }
        finally
        {
            target.Disposed -= onDisposed;
        }
    }

    /// <summary>同步封送（无返回值）。</summary>
    public static void DispatchIfNeeded(Control? target, Action action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        DispatchIfNeeded(target, () => { action(); return true; });
    }

    /// <summary>
    /// 异步封送：跨线程 BeginInvoke + TCS（不阻塞调用线程），已在线程/无目标直接执行。
    /// 与同步版 <see cref="DispatchIfNeeded{TResult}(Control?, Func{TResult})"/> 对齐：
    /// 超阈值只告警不截断，目标释放 ⇒ <see cref="ObjectDisposedException"/>。
    /// </summary>
    public static async Task<TResult> DispatchIfNeededAsync<TResult>(Control? target, Func<TResult> func)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));

        if (target == null || !target.InvokeRequired)
            return func();

        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler onDisposed = (_, _) => tcs.TrySetException(HostClosed(target));
        target.Disposed += onDisposed;
        try
        {
            target.BeginInvoke(new Action(() =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }));

            if (await Task.WhenAny(tcs.Task, Task.Delay(SyncDispatchWarnAfterMs)).ConfigureAwait(false) != tcs.Task)
                WarnSlowDispatch(target, sync: false);

            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            target.Disposed -= onDisposed;
        }
    }

    private static ObjectDisposedException HostClosed(Control target)
        => new(target.GetType().Name, "宿主控件已释放，封送无法完成（不再以墙钟超时伪造失败）。");

    internal static void WarnSlowDispatch(Control target, bool sync)
        => FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("UiDispatcher_dispatch_slow",
            new
            {
                sync,
                thresholdMs = SyncDispatchWarnAfterMs,
                control = target.GetType().Name,
                note = "封送未在阈值内完成，继续等待真实完成（不截断）"
            });
}
