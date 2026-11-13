#nullable enable

using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ContractFramework.Runtime;
using Modules.Threading;
using UiBackend.Html;

namespace FrontEndDriven.Shared.Utils;

/// <summary>
/// UI 线程封送核心（同步封送的唯一执行体）：BeginInvoke + TaskCompletionSource，防自锁（EL-4 语义）。
/// <para>上界一律经 <see cref="WaitBound"/> 显式声明、由 <see cref="BoundedWait"/> 执行：
/// 到告警节拍只告警，到放弃上界返回 <see cref="TimeoutOutcome.Abandoned"/>（≠ 超时：委托可能仍在跑）。</para>
/// <para>本类不提供「无上界」便捷重载——无界只能由调用方显式构造 <see cref="WaitBound.Unbounded"/>（必带理由）声明。</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class UiDispatcherCore
{
    /// <summary>
    /// 已发布告警节拍常量（PublicApiAdditive 冻结值，内部已零读）：实际节拍唯一写者 = <see cref="UiThreadMarshaler.MarshalWarnAfterMs"/>，
    /// 保留仅为不删/不改已发布签名；新调用点不得据此另立预算。
    /// </summary>
    public const int SyncDispatchWarnAfterMs = 5000;

    /// <summary>源兼容重载的默认上界：直接复用封送器的单一声明（<c>ui.marshal</c>），无界不再是任何默认路径。</summary>
    public static WaitBound DefaultMarshalBound => UiThreadMarshaler.MarshalBound;

    /// <summary>
    /// 在目标控件所属 UI 线程同步执行委托并返回结果（源兼容重载，全仓内部读点 = 0）：
    /// 上界 = <see cref="DefaultMarshalBound"/>（不再无界），放弃 ⇒ 抛 <see cref="TimeoutException"/>。
    /// </summary>
    public static TResult DispatchIfNeeded<TResult>(Control? target, Func<TResult> func)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));
        var result = DispatchIfNeeded(target, func, DefaultMarshalBound, default);
        RethrowIfNotCompleted(result);
        return result.Value!;
    }

    /// <summary>
    /// 同步封送（唯一执行体）：返回 <see cref="TimeoutResult{TResult}"/>，
    /// 到 <see cref="WaitBound.GiveUpAfterMs"/> 返回 <see cref="TimeoutOutcome.Abandoned"/>——<b>不抛超时</b>。
    /// </summary>
    public static TimeoutResult<TResult> DispatchIfNeeded<TResult>(
        Control? target, Func<TResult> func, WaitBound bound, CancellationToken cancellationToken = default)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));
        bound.Validate();

        if (target == null || IsOnTargetThread(target))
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
                // 放弃 = 独立判据形态（≠ TimedOut）：日志 + 失败事实双落，否则「封送永远等」重新变回无声。
                WarnSlowDispatch(target, true, bound, result.Elapsed, abandoned: true);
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

    /// <summary>
    /// 「调用线程是否就是目标控件的 UI 线程」：判定唯一实现 = <see cref="ThreadAffinityJudge.Evaluate"/>。
    /// <para>本入口沿用既有语义：<c>InvokeRequired</c> 无条件权威（句柄未建时它恒为 false ⇒ 判为同线程并内联），
    /// 因此这里只把探针结论交给统一判定，不改变「句柄前内联」的既有行为。</para>
    /// </summary>
    private static bool IsOnTargetThread(Control target)
        => ThreadAffinityJudge.Evaluate(
                probeOnTarget: !target.InvokeRequired,
                probeAuthoritative: true,
                declaredThreadId: 0,
                context: null)
            .IsOnTarget;

    /// <summary>同步封送（无返回值，带同一上界声明）。</summary>
    public static TimeoutResult<bool> DispatchIfNeeded(
        Control? target, Action action, WaitBound bound, CancellationToken cancellationToken = default)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        return DispatchIfNeeded(target, () => { action(); return true; }, bound, cancellationToken);
    }

    /// <summary>
    /// 同步封送（无返回值，源兼容重载，全仓内部读点 = 0）：上界 = <see cref="DefaultMarshalBound"/>，
    /// 放弃 ⇒ 抛 <see cref="TimeoutException"/>（不把放弃静默当成功）。
    /// </summary>
    public static void DispatchIfNeeded(Control? target, Action action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        RethrowIfNotCompleted(DispatchIfNeeded(target, () => { action(); return true; }, DefaultMarshalBound, default));
    }

    /// <summary>
    /// 异步封送（源兼容重载，全仓内部读点 = 0）：不阻塞调用线程，但有界等待同一 <see cref="DefaultMarshalBound"/>，
    /// 放弃 ⇒ <see cref="TimeoutException"/>（原「无限 await」通道已收）。
    /// </summary>
    public static async Task<TResult> DispatchIfNeededAsync<TResult>(Control? target, Func<TResult> func)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));

        if (target == null || IsOnTargetThread(target))
            return func();

        var bound = DefaultMarshalBound;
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

            var result = await BoundedWait.AwaitAsync(tcs.Task, bound, default,
                (waitBound, elapsed) => WarnSlowDispatch(target, false, waitBound, elapsed)).ConfigureAwait(false);
            RethrowIfNotCompleted(result);
            return result.Value!;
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
        if (result.Outcome == TimeoutOutcome.Cancelled)
            throw new OperationCanceledException("[ui.dispatch] 封送被取消（源兼容重载无调用方令牌）");
        ExceptionDispatchInfo.Capture(result.Error ?? new TimeoutException("[ui.dispatch] 封送未完成")).Throw();
    }

    /// <summary>
    /// 封送等待可见化：同一判据键区分「仍在等」与「已放弃」，并带 bound 与实测耗时。
    /// <para>仍在等走既有键（模板占位符不变，事实入 note）；已放弃走独立键，使两者在日志可判读。</para>
    /// </summary>
    internal static void WarnSlowDispatch(
        Control target, bool sync, in WaitBound bound, TimeSpan elapsed, bool abandoned = false)
    {
        var elapsedMs = (int)Math.Min(int.MaxValue, (long)elapsed.TotalMilliseconds);

        if (abandoned)
        {
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("UiDispatcher_dispatch_abandoned",
                new
                {
                    sync,
                    bound = bound.Label,
                    giveUpAfterMs = bound.GiveUpAfterMs,
                    elapsedMs,
                    control = target.GetType().Name
                });
            return;
        }

        FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("UiDispatcher_dispatch_slow",
            new
            {
                sync,
                thresholdMs = bound.EffectiveWarnAfterMs,
                control = target.GetType().Name,
                note = bound.IsBounded
                    ? $"bound={bound.Label}, giveUpAfterMs={bound.GiveUpAfterMs}, elapsedMs={elapsedMs}, 仍在等待"
                    : $"bound={bound.Label}, 无放弃上界（{bound.UnboundedReason}）, elapsedMs={elapsedMs}, 仍在等待"
            });
    }
}
