#nullable enable

using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ContractFramework.Runtime;
using Modules.Threading;

namespace FrontEndDriven.Shared.Utils;

/// <summary>
/// UI 线程封送核心（单一权威实现）：BeginInvoke + TaskCompletionSource + 上界声明，防自锁（EL-4 语义）。
/// 消除 WinFormsUIDispatcher.Send 与 UiThreadHelper.DispatchIfNeeded 的同构重复与缺陷漂移
/// （两处曾各自复制"BeginInvoke + TCS + 5s 超时 + 异常回传"，修复只落一处漂移）。
/// 语义：目标为空/已在线程（InvokeRequired=false）→ 直接执行；跨线程 → 封送。
/// <para>上界一律经 <see cref="WaitBound"/> 声明、由 <see cref="BoundedWait"/> 执行：
/// 到告警节拍只告警，到放弃上界返回 <see cref="TimeoutOutcome.Abandoned"/>（≠ 超时：委托可能仍在跑）。</para>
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
    /// <para>现语义：该值只是告警节拍；放弃上界由调用方经 <see cref="WaitBound.GiveUpAfterMs"/> 声明
    /// （不再"到点只告警、永不放弃"——那会让 UI 失活时的出口消失）。</para>
    /// </summary>
    public const int SyncDispatchWarnAfterMs = 5000;

    /// <summary>无上界等待的显式理由（禁"没写就是无界"：无界须可枚举、可判红）。</summary>
    private const string UnboundedReason =
        "历史调用点未声明上界（唯一出口仍是宿主生命周期 Control.Disposed）；新调用点必须改用 WaitBound.Bounded";

    /// <summary>旧无参（无界）重载使用的上界声明：告警节拍 5s，无放弃上界（理由见上）。</summary>
    private static readonly WaitBound UnboundedSync =
        WaitBound.Unbounded("ui.dispatch.sync", UnboundedReason, SyncDispatchWarnAfterMs);

    /// <summary>
    /// 在目标控件所属 UI 线程同步执行委托并返回结果（任一线程；**无上界**，源兼容重载）。
    /// 已在线程/无目标 → 直接执行；否则封送并按 <see cref="UnboundedSync"/> 只告警不放弃；
    /// 目标释放 ⇒ <see cref="ObjectDisposedException"/>；委托异常原样回抛。
    /// </summary>
    public static TResult DispatchIfNeeded<TResult>(Control? target, Func<TResult> func)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));
        var result = DispatchIfNeeded(target, func, UnboundedSync, default);
        RethrowIfNotCompleted(result);
        return result.Value!;
    }

    /// <summary>
    /// 带上界与取消令牌的同步封送（唯一执行体）：返回 <see cref="TimeoutResult{TResult}"/>，
    /// 到 <see cref="WaitBound.GiveUpAfterMs"/> 返回 <see cref="TimeoutOutcome.Abandoned"/>——
    /// <b>不抛超时</b>，使「放弃等待」与「超时失败」在调用点可区分（前者被等方可能仍在执行）。
    /// <para>告警只在**未达放弃上界**时打（到点即放弃，不再把"即将放弃"当慢告警）。</para>
    /// </summary>
    public static TimeoutResult<TResult> DispatchIfNeeded<TResult>(
        Control? target, Func<TResult> func, WaitBound bound, CancellationToken cancellationToken = default)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));
        bound.Validate();

        if (target == null || !target.InvokeRequired)
        {
            try
            {
                return new TimeoutResult<TResult>(TimeoutOutcome.Completed, func(), null, TimeSpan.Zero);
            }
            catch (Exception ex)
            {
                return new TimeoutResult<TResult>(TimeoutOutcome.Failed, default, ex, TimeSpan.Zero);
            }
        }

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

            var result = BoundedWait.Wait(tcs.Task, bound, cancellationToken,
                (waitBound, elapsed) => WarnSlowDispatch(target, true, waitBound, elapsed));

            if (result.Outcome == TimeoutOutcome.Abandoned)
            {
                // 放弃 = 独立判据形态（≠ TimedOut）：必须入账，否则"封送永远等"重新变回无声。
                JudgmentHub.Publish(JudgmentFact.Fail(
                    "ui",
                    target.GetType().Name,
                    "dispatch-abandoned",
                    $"{bound.Label} 封送超过上界 {bound.GiveUpAfterMs}ms 未完成：放弃等待（委托可能仍在 UI 队列）",
                    JudgmentCounts.Of(
                        ("giveUpAfterMs", bound.GiveUpAfterMs),
                        ("elapsedMs", (int)Math.Min(int.MaxValue, (long)result.Elapsed.TotalMilliseconds)))));
            }

            return result;
        }
        finally
        {
            target.Disposed -= onDisposed;
        }
    }

    /// <summary>同步封送（无返回值，无上界；源兼容）。</summary>
    public static void DispatchIfNeeded(Control? target, Action action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        DispatchIfNeeded(target, () => { action(); return true; }, UnboundedSync, default);
    }

    /// <summary>同步封送（无返回值，带上界/令牌）。</summary>
    public static TimeoutResult<bool> DispatchIfNeeded(
        Control? target, Action action, WaitBound bound, CancellationToken cancellationToken = default)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        return DispatchIfNeeded(target, () => { action(); return true; }, bound, cancellationToken);
    }

    /// <summary>
    /// 同步封送并带毫秒上界（源兼容重载）：等价于 <see cref="DispatchIfNeeded{TResult}(Control?, Func{TResult}, WaitBound, CancellationToken)"/>
    /// 的 <see cref="WaitBound.Bounded(string, int, int)"/> 形态；放弃时抛 <see cref="TimeoutException"/>（返回值契约不变）。
    /// <para>新调用点应直接用 <see cref="WaitBound"/> 重载，以便把「放弃」当独立结果处理而不是异常。</para>
    /// </summary>
    public static TResult DispatchIfNeeded<TResult>(Control? target, Func<TResult> func, int giveUpAfterMs)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));
        if (giveUpAfterMs <= 0) return DispatchIfNeeded(target, func);

        var bound = WaitBound.Bounded("ui.dispatch.sync.bounded", giveUpAfterMs, SyncDispatchWarnAfterMs);
        var result = DispatchIfNeeded(target, func, bound, default);
        RethrowIfNotCompleted(result);
        return result.Value!;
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

    /// <summary>非 Completed 即按原异常形态回抛（源兼容重载的返回值契约：失败/放弃仍抛）。</summary>
    private static void RethrowIfNotCompleted<TResult>(in TimeoutResult<TResult> result)
    {
        if (result.Outcome == TimeoutOutcome.Completed) return;
        ExceptionDispatchInfo.Capture(result.Error ?? new TimeoutException($"[ui.dispatch] {result.Outcome}")).Throw();
    }

    internal static void WarnSlowDispatch(Control target, bool sync)
        => WarnSlowDispatch(target, sync, UnboundedSync, TimeSpan.FromMilliseconds(SyncDispatchWarnAfterMs));

    /// <summary>慢告警（节拍由 <see cref="WaitBound.EffectiveWarnAfterMs"/> 决定；已到放弃上界则不再告警）。</summary>
    private static void WarnSlowDispatch(Control target, bool sync, in WaitBound bound, TimeSpan elapsed)
    {
        if (bound.IsBounded && elapsed.TotalMilliseconds >= bound.GiveUpAfterMs) return;
        FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("UiDispatcher_dispatch_slow",
            new
            {
                sync,
                thresholdMs = bound.EffectiveWarnAfterMs,
                control = target.GetType().Name,
                note = "封送未在阈值内完成，继续等待真实完成（不截断）"
            });
    }
}
