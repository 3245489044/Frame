#nullable enable

using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Forms;
using FrontEndDriven.Shared.Utils;
using FrontEndDriven.Utils;
using Modules.Threading;
using TConfig.Abstractions;
using UiBackend.Html;

namespace FrontEndDriven.Services;

public sealed class WinFormsUIDispatcher : IUIDispatcher
{
    /// <summary>
    /// 异步封送的显式无界声明（非默认路径）：`InvokeAsync` 不阻塞调用方，故不设放弃上界；
    /// 唯一出口 = 宿主控件 <c>Disposed</c>（放弃会让调用方把「仍在执行」误判成「未执行」）。
    /// </summary>
    private static readonly WaitBound AsyncDispatchBound = WaitBound.Unbounded(
        "ui.dispatch.async",
        "异步封送不阻塞调用方（无预算压力），唯一出口 = 宿主控件 Disposed",
        UiThreadMarshaler.MarshalWarnAfterMs);

    private readonly Control _pumpControl;
    private readonly Func<bool> _hostAlive;
    private readonly ThreadAffinity _uiAffinity;
    private int _droppedAfterHostClosed;

    public WinFormsUIDispatcher(Control? pumpControl = null, Func<bool>? hostAlive = null)
    {
        if (pumpControl is null)
        {
            _pumpControl = new Control();
            _pumpControl.CreateControl();
        }
        else
        {
            _pumpControl = pumpControl;
        }
        _hostAlive = hostAlive ?? (static () => true);

        // 亲和声明（显式证据，不另立判据）：
        // ① 句柄已创建 ⇒ 精确探针 `!InvokeRequired`（此时它精确，句柄未建时恒 false 是已知坑，故不作证据）；
        // ② 句柄未建 ⇒ 回退到「构造点所在同步上下文实例」（旧判据 `Current is WindowsFormsSynchronizationContext`
        //    的等价形态，改为实例相等，与 MainThreadDispatcher 同口径）。
        _uiAffinity = ThreadAffinity.ForProbe(
            nameof(WinFormsUIDispatcher),
            probe: () => !_pumpControl.InvokeRequired,
            probeAuthoritative: () => _pumpControl.IsHandleCreated,
            fallbackContext: SynchronizationContext.Current);
    }

    public bool IsUIThread => _uiAffinity.IsOnTargetThread;

    /// <summary>IEF+ C3：宿主已关闭/控件已释放导致被丢弃的投递计数（可见化；关窗后 0 异常）。</summary>
    public int DroppedAfterHostClosed => System.Threading.Volatile.Read(ref _droppedAfterHostClosed);

    /// <summary>
    /// IEF+ C3：栅栏投递——仅当 <c>HostAlive ∧ IsHandleCreated ∧ !IsDisposed</c> 才封送；不可达 ⇒
    /// 计数 + 丢弃（不抛 <c>BeginInvoke</c> 异常），关窗后事件投递不再制造 ObjectDisposedException。
    /// <para>A 线契约：UI 线程调用同样进入消息队列（<c>BeginInvoke</c>），不再内联执行。
    /// 内联会让上游 <c>await</c> 与相位让点失效，必须显式使用 <see cref="PostInline"/>。</para>
    /// </summary>
    public bool TryPost(Action action)
    {
        if (action == null) return false;
        if (!HostAcceptsDispatch()) return false;

        // 存活检查与 BeginInvoke 之间仍有关窗竞态（检查通过后句柄被销毁）：
        // 必须在本处兜住，兑现「不可达 ⇒ 计数 + 丢弃（不抛 BeginInvoke 异常）」的承诺。
        try
        {
            _pumpControl.BeginInvoke(action);
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            System.Threading.Interlocked.Increment(ref _droppedAfterHostClosed);
            return false;
        }
    }

    /// <summary>
    /// 显式内联投递：仅当调用方已在 UI 线程且回调必须同步完成时使用；非 UI 线程退化为排队。
    /// </summary>
    public bool PostInline(Action action)
    {
        if (action == null) return false;
        if (!HostAcceptsDispatch()) return false;

        if (IsUIThread)
        {
            action();
            return true;
        }

        try
        {
            _pumpControl.BeginInvoke(action);
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            System.Threading.Interlocked.Increment(ref _droppedAfterHostClosed);
            return false;
        }
    }

    public void Post(Action action)
    {
        if (action == null)
            throw new ArgumentNullException(nameof(action));

        TryPost(action); // 兼容入口：内部走栅栏（关窗后静默丢弃，不再抛 BeginInvoke 异常）
    }

    public void Send(Action action)
    {
        if (action == null)
            throw new ArgumentNullException(nameof(action));

        if (IsUIThread)
        {
            action();
            return;
        }

        // C3：同步封送同样过栅栏——关窗后计数并丢弃，避免 BeginInvoke 抛 ObjectDisposedException
        // 与 TryPost/PostInline 形成两套存活判据。
        if (!HostAcceptsDispatch()) return;

        // 统一封送核心（UiDispatcherCore，与 UiThreadHelper.DispatchIfNeeded 同一权威，消除缺陷漂移）：
        // 有界：上界 = WriteBackMarshalBound（数值唯一来源 = UiThreadMarshaler.MarshalGiveUpMs）；放弃 ⇒ 抛 TimeoutException
        // （显式失败，不再无限期挂住调用线程）；委托异常由核心原样回抛（InvalidOperationException 包装由调用方/适配层承担）。
        UiThreadHelper.DispatchIfNeeded(_pumpControl, action);
    }

    public async Task InvokeAsync(Func<Task> asyncFunc)
    {
        if (asyncFunc == null)
            throw new ArgumentNullException(nameof(asyncFunc));

        // 统一走带栅栏/超时的异步封送（与 TryPost/Send 同一存活判定，消除关窗后永久挂起）。
        await InvokeAsync(async () => { await asyncFunc(); return true; }).ConfigureAwait(false);
    }

    public async Task<T> InvokeAsync<T>(Func<Task<T>> asyncFunc)
    {
        if (asyncFunc == null)
            throw new ArgumentNullException(nameof(asyncFunc));

        if (IsUIThread)
            return await asyncFunc();

        // E-02：需要返回值的异步封送在宿主关闭后不能返回 default!（调用方会立即解引用 ⇒ NRE，
        // 且被上层误当成功/空数据）。明确以 ObjectDisposedException 报告失败，由调用方显式分支。
        if (!HostAcceptsDispatch())
            throw HostClosedException();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 失败上界改为宿主生命周期：控件释放 ⇒ 立即失败；不再用墙钟超时把「UI 正在做长任务」判成失败。
        EventHandler onDisposed = (_, _) => tcs.TrySetException(HostClosedException());
        _pumpControl.Disposed += onDisposed;
        try
        {
            try
            {
                _pumpControl.BeginInvoke((Action)(async () =>
                {
                    try { tcs.TrySetResult(await asyncFunc()); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }));
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
                System.Threading.Interlocked.Increment(ref _droppedAfterHostClosed);
                throw HostClosedException();
            }

            var clock = Stopwatch.StartNew();
            if (await Task.WhenAny(tcs.Task, Task.Delay(AsyncDispatchBound.EffectiveWarnAfterMs))
                    .ConfigureAwait(false) != tcs.Task)
            {
                UiDispatcherCore.WarnSlowDispatch(_pumpControl, false, AsyncDispatchBound, clock.Elapsed);
            }

            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pumpControl.Disposed -= onDisposed;
        }
    }

    /// <summary>投递栅栏：宿主存活 ∧ 控件未释放 ∧ 句柄已创建；不可达则计数并丢弃（与 <see cref="TryPost"/> 同口径）。</summary>
    private bool HostAcceptsDispatch()
    {
        if (!_hostAlive() || _pumpControl.IsDisposed || !_pumpControl.IsHandleCreated)
        {
            System.Threading.Interlocked.Increment(ref _droppedAfterHostClosed);
            return false;
        }
        return true;
    }

    private ObjectDisposedException HostClosedException()
        => new(nameof(WinFormsUIDispatcher), "宿主窗口已关闭或句柄未创建，无法执行需要返回值的 UI 封送。");

    public void AssertUIThread()
    {
        if (!IsUIThread)
            throw new InvalidOperationException(
                "当前操作必须在 UI 线程上执行。请通过 IUIDispatcher.InvokeAsync 封送。");
    }
}