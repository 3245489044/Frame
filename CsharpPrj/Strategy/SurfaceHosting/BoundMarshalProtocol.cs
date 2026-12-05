#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;

namespace Strategy.SurfaceHosting;

/// <summary>采集封送的结果形态（**只有两态**：完成 / 放弃；放弃不抛，由调用方显式分支）。</summary>
public enum MarshalOutcomeKind
{
    /// <summary>UI 线程已执行完采集体，结果可用。</summary>
    Completed = 0,

    /// <summary>超过上界仍未开始执行：本拍放弃，迟到结果丢弃。</summary>
    Abandoned = 1,
}

/// <summary>一次有界封送的实测事实（等待 = 投递到 UI 线程开始执行；执行 = 采集体自身耗时）。</summary>
/// <param name="Kind">结果形态。</param>
/// <param name="WaitMs">
/// 成功 ⇒ **纯排队**毫秒（投递 → UI 线程开始执行，不含采集执行）。
/// <para>放弃 ⇒ 上界**截断值**：本上界覆盖「排队 + 执行」两段（<see cref="BoundedWait"/> 等的是
/// 采集体跑完之后才完成的信号），所以此数只能读成「≥上界」，不得读成「排队等了这么久」。</para>
/// </param>
/// <param name="ExecMs">采集执行毫秒（放弃 ⇒ 0：本拍没有量到执行段，不代表没有执行）。</param>
/// <param name="WorkStarted">
/// 放弃拍专用事实：放弃瞬间 UI 线程**是否已经进入**采集体（标志在采集体入口落笔）。
/// <para><c>false</c> ⇒ 委托尚未开始执行（可确定的只有这一条：本拍采集体没有开跑）；
/// 排队耗时就是 <see cref="WaitMs"/>，其余等待（线程池饥饿、调度抖动等）**未被区分**，不得由本标志归因。</para>
/// <para><c>true</c> ⇒ 采集体已开跑但未跑完，上界被排队与执行共同消耗（迟到结果按协议丢弃）。</para>
/// </param>
public readonly record struct MarshalResult(
    MarshalOutcomeKind Kind,
    double WaitMs,
    double ExecMs,
    bool WorkStarted = false,
    string? AbandonReason = null,
    string? Detail = null);

/// <summary>
/// 有界采集封送的**协议实现**（载体无关）：投递 → 有界等待 → 超时置放弃 → 迟到结果丢弃 → 完成续延回收。
/// <para>为什么必须收在一处：这套编排（<see cref="TaskCompletionSource{TResult}"/> + <see cref="BoundedWait"/> +
/// 续延里回收句柄）若在宿主与其它封送点各写一份，就是第二实现；结论载体也只是「
/// <see cref="WaitBound.Bounded"/> 调用点唯一」这一条结构事实。</para>
/// <para>载体只提供两个委托：<paramref name="post"/>（把工作投到 UI 线程并返回句柄）与
/// <paramref name="release"/>（回收句柄）。窗口/控件类型一律不出现在本工程。</para>
/// <para>放弃时被投递的工作可能稍后仍被执行：本类用放弃标志让**迟到结果不写回**，并在完成续延里回收句柄
/// （不阻塞、不占线程——冻结期内不排队任何工作）。</para>
/// <para>**量纲纪律**：上界是一条预算，不是一段计时。它同时覆盖「排队等 UI 线程」与「采集体执行」，
/// 因此从 <see cref="MarshalOutcomeKind.Abandoned"/> 不能推出「UI 线程没进入采集」——只能推出
/// 「排队 + 执行之和超过了上界」。两段的区分由 <see cref="MarshalResult.WorkStarted"/> 承担：
/// 该标志在采集体入口落笔，放弃时读取，是唯一可测的区分事实。</para>
/// </summary>
public static class BoundMarshalProtocol
{
    /// <summary>
    /// 执行一次有界封送。
    /// </summary>
    /// <param name="post">投递工作到 UI 线程，返回可回收句柄（实现方 = 载体的 <c>BeginInvoke</c>）。</param>
    /// <param name="release">回收句柄（实现方 = 载体的 <c>EndInvoke</c>；UI 线程执行完之后调用）。</param>
    /// <param name="work">采集体（只允许在 UI 线程执行）。</param>
    /// <param name="bound">上界声明（唯一出处由调用方持有，便于跨文件复算）。</param>
    /// <param name="onAbandoned">放弃时的阻塞记账回调（可空；异常被隔离，不影响放弃结论）。</param>
    public static MarshalResult Run(
        Func<Action, IAsyncResult> post,
        Action<IAsyncResult> release,
        Action work,
        WaitBound bound,
        Action<string>? onAbandoned = null)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(work);
        bound.Validate();

        var started = SurfaceFrameTiming.Timestamp();
        var waitMs = 0.0;
        var execMs = 0.0;
        var abandoned = 0;
        var workStarted = 0;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handle = post(() =>
        {
            try
            {
                // 已超时放弃 ⇒ 迟到结果丢弃：不执行采集体，也不改写任何宿主状态。
                if (Volatile.Read(ref abandoned) != 0) return;
                waitMs = SurfaceFrameTiming.ElapsedMs(started);
                // 量纲分界点：此标志之上 = 排队，之下 = 执行（放弃时读它区分两段）。
                Volatile.Write(ref workStarted, 1);
                var execStarted = SurfaceFrameTiming.Timestamp();
                work();
                execMs = SurfaceFrameTiming.ElapsedMs(execStarted);
            }
            finally
            {
                // 无论执行/跳过/抛异常，都要放行等待方（否则放弃之外的失败会挂住调用线程）。
                completion.TrySetResult(true);
            }
        });

        var wait = BoundedWait.Wait(completion.Task, bound);
        if (wait.Outcome != TimeoutOutcome.Completed)
        {
            Volatile.Write(ref abandoned, 1);
            NotifyAbandoned(onAbandoned, $"{bound.Label}-timeout");

            // 迟到回收：完成续延里 EndInvoke，不阻塞、不占线程。
            _ = completion.Task.ContinueWith(
                static (_, state) =>
                {
                    var (releaseHandle, asyncResult) = ((Action<IAsyncResult>, IAsyncResult))state!;
                    try
                    {
                        releaseHandle(asyncResult);
                    }
                    catch (Exception)
                    {
                        // 窗体已释放：无可回收的结果；放弃本身已记账，不在此改写别的语义。
                    }
                },
                (release, handle),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);

            return new MarshalResult(
                MarshalOutcomeKind.Abandoned,
                SurfaceFrameTiming.ElapsedMs(started),
                0,
                WorkStarted: Volatile.Read(ref workStarted) != 0,
                AbandonReason: "wait-timeout",
                Detail: $"{bound.Label}-timeout");
        }

        try
        {
            release(handle);
        }
        catch (Exception ex)
        {
            // EndInvoke 会重抛 UI 委托体异常；不能让它逃逸成 ThreadException，也不能把未确认的采集伪装成 Completed。
            var detail = "release-failed:" + ex.GetType().Name + ":" + ex.Message;
            NotifyAbandoned(onAbandoned, detail);
            return new MarshalResult(
                MarshalOutcomeKind.Abandoned,
                waitMs,
                execMs,
                WorkStarted: Volatile.Read(ref workStarted) != 0,
                AbandonReason: "release-failed",
                Detail: detail);
        }
        return new MarshalResult(MarshalOutcomeKind.Completed, waitMs, execMs);
    }

    private static void NotifyAbandoned(Action<string>? onAbandoned, string reason)
    {
        if (onAbandoned is null) return;
        try
        {
            onAbandoned(reason);
        }
        catch
        {
            // 记账回调不得反向打断放弃路径。
        }
    }
}
